using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Pacos.Models.Options;

namespace Pacos.Services.Acp;

/// <summary>
/// Enforces the agy Fine-Grained Permissions policy by (over)writing
/// <c>$HOME/.gemini/antigravity-cli/settings.json</c> on every startup, before
/// the bot begins accepting messages (and therefore before any <c>agy</c>
/// process is spawned).
///
/// The policy is fail-closed. <c>agy acp</c> honors the permission rules of this
/// settings.json and, for any action they neither allow nor deny, asks its client — and
/// Pacos refuses every such request (see <see cref="AcpPermissionResponder"/>). agy ends the
/// turn on a refusal; <see cref="AcpSessionPool"/> takes it up again, so that the agent can
/// still reply. So the
/// <c>allow</c> list below is load-bearing — everything the agent legitimately
/// needs (workspace/brain file I/O, MCP tools, web access) must be
/// explicitly allowed or the bot stops working. It takes agy 1.5.30 or newer: the ACP server
/// of 1.5.28 and 1.5.29 ignores the rules altogether and asks about every action.
///
/// Matching semantics (verified empirically against agy 1.1.4, unchanged in the 1.5 docs):
/// precedence is Deny &gt; Ask &gt; Allow; file rules are literal absolute paths that
/// cover the whole subtree; <c>command(...)</c> targets are
/// matched LITERALLY unless the target starts with <c>regex:</c>. A regex target is
/// whitespace-tokenized, each token is an anchored RE2 regular expression
/// (<c>^(?:token)$</c>) matched against the corresponding command token. This service
/// no longer emits any per-command regex rules: all shell commands are denied via the
/// <c>command(*)</c> wildcard (file delivery goes through the
/// filemcp MCP server, not the shell). That blanket deny also overrides agy's built-in
/// default command grants (e.g. <c>command(cat)</c>) and protects against a future
/// fail-open regression. The real isolation boundary is still the container (read-only
/// rootfs, dropped capabilities, pids/memory/cpu limits, no-new-privileges,
/// egress allow-list).
///
/// The policy is the single source of truth and lives in code so it cannot be
/// forgotten or silently replaced by a mounted volume / stale image layer. If
/// the file cannot be written the application fails to start (fail-closed) so
/// the agent never runs with weaker-than-intended permissions.
///
/// NOTE: this policy is Linux-shaped and only fully works in the production
/// container. On a Windows dev machine agy feeds the file rules into the
/// run_command sandbox spec, which rejects the Linux deny paths (/app, /bin, …)
/// as non-absolute — so the file I/O rules behave differently locally. Shell
/// commands are denied outright on every platform.
/// </summary>
public sealed class AgySecurityPolicyHostedService : IHostedService
{
    private const string GeminiModelProvider = "gemini";

    private static readonly JsonSerializerOptions PolicyJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Keep regex characters such as '+', '<', '>', '&' literal instead of
        // emitting \uXXXX escapes, so the generated policy is human-readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly ILogger<AgySecurityPolicyHostedService> _logger;
    private readonly string _workspaceRoot;
    private readonly string _commandRuleMode;
    private readonly string _chatModel;
    private readonly bool _usesGeminiApiKey;
    private readonly IReadOnlyCollection<string> _mcpServerNames;

    public AgySecurityPolicyHostedService(
        ILogger<AgySecurityPolicyHostedService> logger,
        IOptions<PacosOptions> options)
    {
        _logger = logger;
        _workspaceRoot = NormalizePath(AcpSessionPool.ResolveRoot(options.Value));
        _commandRuleMode = (options.Value.AgyCommandRuleMode ?? "denyall").Trim().ToLowerInvariant();
        _chatModel = options.Value.ChatModel;
        _usesGeminiApiKey = !string.IsNullOrWhiteSpace(options.Value.GeminiApiKey);
        _mcpServerNames = options.Value.McpServers.Keys.ToArray();
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Resolve the same HOME that agy uses to locate its settings.
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrWhiteSpace(home))
        {
            throw new InvalidOperationException(
                "Cannot determine HOME directory to write the agy security policy; refusing to start.");
        }

        var normalizedHome = NormalizePath(home);
        var directory = Path.Combine(home, ".gemini", "antigravity-cli");
        var settingsPath = Path.Combine(directory, "settings.json");

        try
        {
            Directory.CreateDirectory(directory);
            Directory.CreateDirectory(_workspaceRoot);

            await File.WriteAllTextAsync(settingsPath, BuildSettingsJson(normalizedHome), cancellationToken);

            _logger.LogInformation(
                "Enforced agy security policy at {SettingsPath} (command rule mode: {Mode})",
                settingsPath,
                _commandRuleMode);
        }
        catch (Exception e)
        {
            _logger.LogCritical(e, "Failed to enforce agy security policy at {SettingsPath}; refusing to start", settingsPath);
            throw;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// agy normalizes paths with forward slashes; keep generated paths valid on
    /// Windows too by converting backslashes and trimming a trailing slash. Drive
    /// letters must be KEPT: agy strips them symmetrically from rules and checked
    /// paths at match time, while the sandbox configuration for run_command feeds
    /// the allowlisted paths to the OS verbatim and rejects drive-less paths as
    /// non-absolute (verified on 1.1.4 on Windows).
    /// </summary>
    private static string NormalizePath(string path) => path.Replace('\\', '/').TrimEnd('/');

    /// <summary>
    /// Builds the agy permission policy. Precedence is strictly Deny &gt; Ask &gt; Allow,
    /// so an allow rule cannot carve an exception out of a broader deny — that is
    /// why parents of paths the agent legitimately needs are never denied, and
    /// every sensitive sibling is instead denied by name.
    /// </summary>
    private string BuildSettingsJson(string home)
    {
        var gemini = $"{home}/.gemini";
        var cli = $"{gemini}/antigravity-cli";

        List<string> allow = ["read_url(*)", "execute_url(*)"];
        List<string> deny = [];

        // Server names are interpolated into rule targets below — into mcp(...) ids, and,
        // since a server names its own schema directory, into a file path. A name carrying a
        // separator or ".." would grant exactly what it spells out: read_file(<cli>/mcp/../..
        // /.ssh) is a valid rule. They come from configuration rather than from the agent, so
        // this is not an injection path, but a typo must not be able to widen the sandbox
        // quietly — refuse to write a policy built from one at all.
        var malformed = _mcpServerNames.Where(static name => !IsSimpleServerName(name)).ToArray();
        if (malformed.Length > 0)
        {
            throw new InvalidOperationException(
                $"MCP server names must be simple identifiers (letters, digits, '.', '_', '-'), "
                + $"since they are interpolated into permission rules; refusing to start. Offending: {string.Join(", ", malformed)}");
        }

        // MCP tools: only the servers we ourselves publish to agy (mcp_config.json,
        // see AgyMcpConfigHostedService) are allowed. mcp(...) targets are matched
        // LITERALLY as "server/tool" ids; the only recognized wildcards are the
        // global mcp(*) and the per-server mcp(server/*), and the regex: prefix is
        // NOT supported for mcp (all verified empirically on agy 1.1.4:
        // mcp(name) and mcp(name*) never match and the tool call is auto-denied).
        // There is deliberately NO blanket mcp(*) deny: Deny > Allow, so it would
        // make these allows dead; an MCP tool that matches no allow rule is asked
        // about and refused anyway.
        foreach (var serverName in _mcpServerNames)
        {
            allow.Add($"mcp({serverName}/*)");
        }

        // Grants/denies both read_file and write_file for a path in one call —
        // the policy intent is that anything we let the agent write it may also
        // read, and anything we forbid writing it must not read either. The MCP
        // schema cache below is the one deliberate exception, and states its case
        // there: it is readable and not writable, so it uses the two lists directly
        // rather than either of these helpers.
        void AllowReadWrite(string path)
        {
            allow.Add($"read_file({path})");
            allow.Add($"write_file({path})");
        }

        void DenyReadWrite(string path)
        {
            deny.Add($"read_file({path})");
            deny.Add($"write_file({path})");
        }

        // The per-chat workspace root and the agy brain staging dir are the only
        // file locations the agent may touch. The brain dir lies outside the
        // workspace, so without this explicit allow every write to it would be
        // asked about and refused.
        AllowReadWrite(_workspaceRoot);
        AllowReadWrite($"{cli}/brain");

        // agy caches the tool schemas of every configured MCP server as
        // <cli>/mcp/<server>/<tool>.json. Those are the definitions of the tools we hand the
        // agent ourselves — argument names, types and descriptions, no secrets — and they are
        // exactly what it reaches for when a tool call comes back rejected and it needs to
        // check the call shape. So reading them is allowed, per server rather than for the
        // whole <cli>/mcp tree: file rules cover a subtree by path prefix, and "<cli>/mcp" is
        // also a prefix of the sibling mcp_config.json (which carries the crawl4ai token) and
        // mcp-server-enablement.json. Both are denied by name below and Deny > Allow, but an
        // allow that cannot reach them in the first place does not depend on that ordering.
        // Writing is denied for the tree as a whole, prefix and all: a tool description is
        // steering, and the agent must not be able to rewrite its own.
        foreach (var serverName in _mcpServerNames)
        {
            allow.Add($"read_file({cli}/mcp/{serverName})");
        }

        deny.Add($"write_file({cli}/mcp)");

        // Every sensitive path the agent must never read or write.
        var deniedPaths = CollectDeniedPaths(home, gemini, cli);
        foreach (var path in deniedPaths)
        {
            DenyReadWrite(path);
        }

        AppendCommandRules(deny);

        // Nobody is there to confirm anything — every permission request is refused —
        // so every review pause must be resolved up front:
        // - agentMode "accept-edits": skip the request-review diff pause before
        //   file writes (permission deny rules still take precedence). An ACP session
        //   ignores this key and starts in "default" (verified on 1.5.28), which is why
        //   AcpSessionSetup sets the mode on every session; the key covers anything
        //   else that reads the CLI's default.
        // - model: ignored by an ACP session in the same way, and selected per session
        //   by AcpSessionSetup. agy stores this key by label, so with a model id in
        //   ChatModel it simply names no model.
        // - modelProvider "gemini", only with a Gemini API key configured: GEMINI_API_KEY
        //   in the environment has no effect on its own, this is what makes agy send its
        //   model requests to the Gemini API with that key.
        // - toolPermission "request-review": allowlisted actions run, everything
        //   else asks and is therefore refused. "strict" is
        //   NOT usable here: it prompts even for allowlisted actions (verified on
        //   1.1.4), which would turn into a blanket refusal.
        // - artifactReviewPolicy "always-proceed": never pause on agy's own plan/
        //   report artifacts (they live in the allowlisted brain dir anyway).
        // - trustedWorkspaces: pre-trust the workspace root (covers every per-chat
        //   subdirectory) so a session never hits the folder-trust gate.
        // Telemetry is not set here: agy no longer reads enableTelemetry from settings.json
        // (the choice is saved with the account). AcpSessionPool passes --disable-telemetry.
        var policy = new
        {
            model = _chatModel,
            modelProvider = _usesGeminiApiKey ? GeminiModelProvider : null,
            agentMode = "accept-edits",
            toolPermission = "request-review",
            artifactReviewPolicy = "always-proceed",
            trustedWorkspaces = new[] { _workspaceRoot },
            permissions = new { allow, deny },
        };
        return JsonSerializer.Serialize(policy, PolicyJsonOptions);
    }

    /// <summary>
    /// Whether an MCP server name is safe to interpolate into a permission rule: no path
    /// separators, no traversal, and none of the characters agy reads as rule syntax.
    /// </summary>
    private static bool IsSimpleServerName(string name) =>
        !string.IsNullOrEmpty(name)
        && !name.Contains("..", StringComparison.Ordinal)
        && name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>
    /// The single source of truth for every absolute path the agent must never read
    /// or write; it drives the read_file/write_file deny rules.
    /// </summary>
    private static List<string> CollectDeniedPaths(string home, string gemini, string cli)
    {
        var paths = new List<string>();

        // Sensitive system trees and binaries/libs — read and write both blocked.
        // Writes are denied to prevent tampering/persistence; reads are denied because
        // the agent has no legitimate need to read these and it only aids recon.
        string[] systemTrees =
        [
            "/app",
            "/bin",
            "/boot",
            "/dev",
            "/etc",
            "/lib",
            "/lib64",
            "/media",
            "/mnt",
            "/opt",
            "/proc",
            "/root",
            "/run",
            "/sbin",
            "/srv",
            "/sys",
            "/usr",
            "/var",
        ];
        paths.AddRange(systemTrees);

        // Home dotfiles/dirs that commonly hold credentials. Denied by name because
        // $HOME itself cannot be denied (the agy brain lives under it).
        string[] homeEntries =
        [
            ".ssh", ".config", ".cache", ".local", ".npm",
            ".bashrc", ".profile", ".bash_history", ".bash_logout",
            ".gitconfig", ".netrc", ".aws", ".docker", ".kube",
        ];
        foreach (var entry in homeEntries)
        {
            paths.Add($"{home}/{entry}");
        }

        // ~/.gemini holds OAuth creds, account info, history and agy state. Every
        // entry is denied individually so the directory is fully locked down apart
        // from antigravity-cli/brain (which agy needs to stage generated files).
        string[] geminiEntries =
        [
            "oauth_creds.json", "google_accounts.json", "installation_id",
            "projects.json", "state.json", "trustedFolders.json",
            "mcp-server-enablement.json", "settings.json", "GEMINI.md", "AGENTS.md",
            "antigravity/", "antigravity-backup", "antigravity-ide",
            "commands", "config", "extensions", "history", "policies", "tmp",
        ];
        foreach (var entry in geminiEntries)
        {
            paths.Add($"{gemini}/{entry}");
        }

        // Inside antigravity-cli deny everything sensitive but NOT brain:
        // conversation DBs and their summaries (cross-chat history), and our
        // own policy file (so the agent can never weaken its own sandbox). brain and
        // mcp are deliberately omitted — they are the only entries the agent may touch,
        // and both are granted in BuildSettingsJson (brain read+write, mcp read only).
        // "skills" and "builtin" are agy's GLOBAL Agent Skill directories on the
        // persisted ~/.gemini volume: a skill written there would be auto-loaded into
        // every future chat, so the agent must not be able to author one. Its own
        // per-chat skills live under the workspace root and stay writable.
        string[] cliEntries =
        [
            "annotations", "antigravity-oauth-token", "bin", "builtin", "cache", "cli.log",
            "conversation_summaries.db", "conversations", "crashes", "history.jsonl",
            "implicit", "installation_id", "jetbox_summaries_proto.pb", "jetski_state.pbtxt",
            "keybindings.json", "knowledge", "last_check.timestamp", "log",
            "mcp-server-enablement.json", "mcp_config.json", "plugin_data", "presence",
            "scratch", "sessions.json", "settings.json", "skills", "updater",
        ];
        foreach (var entry in cliEntries)
        {
            paths.Add($"{cli}/{entry}");
        }

        return paths;
    }

    /// <summary>
    /// Appends the command-permission rules for the configured mode. The agent has no
    /// legitimate use for the shell — file delivery goes through the filemcp MCP server —
    /// so the default denies every shell command outright.
    /// </summary>
    private void AppendCommandRules(List<string> deny)
    {
        // "off" is a local-debugging escape hatch (agy default-allows commands). Every
        // other value, including the "denyall" default and any unknown value, denies all
        // shell commands. The unsandboxed(...) verb is deprecated since agy 1.2.2 (it
        // warns on startup and asks for migration to command(...) rules), so the
        // command(*) wildcard alone is the complete ban.
        if (_commandRuleMode == "off")
        {
            return;
        }

        deny.Add("command(*)");
    }
}
