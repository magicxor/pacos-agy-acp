using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using Pacos.Constants;

namespace Pacos.Models.Options;

public sealed class PacosOptions
{
    [Required]
    [RegularExpression(".*:.*")]
    public required string TelegramBotApiKey { get; set; }

    [Required]
    [MinLength(1)]
    public required long[] AllowedChatIds { get; set; }

    /// <summary>
    /// Optional public HTTPS URL Telegram delivers updates to, e.g.
    /// <c>https://pacos.example.com/telegram/webhook</c>. When set, the bot registers this
    /// webhook on startup (with a secret token generated per run) and serves it on the URL's
    /// path, so a reverse proxy must forward that path unchanged to the container's HTTP port.
    /// When empty, the bot deletes any registered webhook and receives updates by long polling.
    /// </summary>
    [AbsoluteHttpsUri]
    public Uri? WebhookUrl { get; set; }

    /// <summary>
    /// The model every chat session runs on: a label or an id from <c>agy models</c>, e.g.
    /// <c>Gemini 4 Hydrogen (High)</c> or <c>gemini-4-hydrogen-high</c> (both include the
    /// thinking level). It is selected for each new session over ACP — agy does not take a
    /// session's model from <c>settings.json</c> — and a name agy does not offer fails the
    /// session instead of silently running another model.
    /// </summary>
    [Required]
    [MinLength(1)]
    public required string ChatModel { get; set; }

    /// <summary>
    /// Optional model to retry a prompt on when the primary <see cref="ChatModel"/>
    /// fails with a quota/rate-limit error (HTTP 429 / RESOURCE_EXHAUSTED). Pick a
    /// model billed against a different quota pool than the primary one (e.g. a
    /// Claude model when the primary is Gemini); like <see cref="ChatModel"/>, the value is a
    /// label or an id from <c>agy models</c>, e.g. <c>Claude Sonnet 5.5 (Medium)</c>.
    /// After a successful fallback turn the chat keeps its fallback session (and
    /// conversation context) until the session is next torn down — by an error, a
    /// reset command or a restart — after which the next session starts on the
    /// primary model again. Empty disables the fallback.
    /// </summary>
    public string? FallbackChatModel { get; set; }

    /// <summary>
    /// The agy (Google Antigravity CLI) executable. Each chat gets its own
    /// <c>agy acp</c> process, the CLI's built-in ACP server.
    /// </summary>
    public string AgyAcpCommand { get; set; } = "agy";

    /// <summary>
    /// Extra flags appended to <c>agy acp</c>, after the ones Pacos always passes
    /// (see <see cref="Services.Acp.AcpSessionPool.BuildArguments"/>), e.g. <c>--log-file</c>.
    /// </summary>
    public string[] AgyAcpArgs { get; set; } = [];

    /// <summary>
    /// Root directory under which per-chat working directories are created.
    /// Each chat gets its own subdirectory (named after the chat id) that becomes
    /// the agy working directory and holds its steering file (AGENTS.md), its agent
    /// skills (.agents/skills) and per-turn temporary input/output folders. When
    /// empty, a folder under the system temp directory is used.
    /// </summary>
    public string? WorkingDirectoryRoot { get; set; }

    /// <summary>
    /// Optional Gemini API key for non-interactive authentication. It is passed to the agy
    /// subprocess as <c>GEMINI_API_KEY</c> and, since the variable has no effect on its own,
    /// <c>modelProvider</c> in <c>settings.json</c> is set to <c>gemini</c> with it, which sends
    /// model requests straight to the Gemini API. The models on offer are then those of the
    /// API key (check <c>agy models</c>), not those of a signed-in account. When empty, agy
    /// relies on its own persisted OAuth credentials (e.g. <c>~/.gemini</c>).
    /// </summary>
    public string? GeminiApiKey { get; set; }

    /// <summary>
    /// Bearer token for the crawl4ai REST backend (sent by the Crawl4AiMcp server as
    /// <c>Authorization: Bearer &lt;token&gt;</c>). Shared secret: the crawl4ai sidecar must be
    /// started with the same value in its <c>CRAWL4AI_API_TOKEN</c> environment variable. This is
    /// mandatory in practice — a token-less crawl4ai 0.9.x binds to loopback only and is
    /// unreachable from the pacos container (every call fails with "Connection refused"). The value
    /// is substituted into the crawl4ai MCP server env in place of
    /// <see cref="Const.Crawl4AiApiTokenPlaceholder"/> at startup by
    /// <see cref="Services.Acp.AgyMcpConfigHostedService"/>.
    /// </summary>
    public string? Crawl4AiApiToken { get; set; }

    /// <summary>
    /// Budget (in seconds) for a single agent turn. Pacos cancels a turn that runs this long
    /// and delivers what it produced so far as timed out; the watchdog that kills an agy which
    /// does not even end the cancelled turn is derived from it (see
    /// <see cref="Services.Acp.AgyTurnTimeouts"/>).
    /// </summary>
    [Range(1, 3600)]
    public int PromptTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// When a chat has been idle (no prompt to the agent) for longer than this
    /// many minutes, the next prompt starts a fresh session — exactly as if the
    /// reset command had been issued — instead of resuming the old conversation.
    /// Resuming replays the whole conversation history to the model on every
    /// turn, so dropping context that has gone stale saves tokens. <c>0</c>
    /// disables the idle reset.
    /// </summary>
    [Range(0, 10080)]
    public int SessionIdleTimeoutMinutes { get; set; } = 180;

    /// <summary>
    /// MCP servers agy should load, keyed by server name. Written to
    /// <c>~/.gemini/config/mcp_config.json</c> on startup by
    /// <see cref="Services.Acp.AgyMcpConfigHostedService"/>; the security policy
    /// allows MCP tool calls only for the server names listed here (for everything
    /// else agy asks Pacos, which refuses). Env values may contain
    /// <see cref="Const.WorkspaceRootPlaceholder"/>, which is replaced at startup
    /// with the resolved workspace root (<see cref="Services.Acp.AcpSessionPool.ResolveRoot"/>),
    /// so file-saving allow-lists always track <see cref="WorkingDirectoryRoot"/>.
    /// </summary>
    [SuppressMessage("Minor Vulnerability", "S5332:Clear-text protocols should not be used", Justification = "Plain http is intentional: container-to-container traffic on the internal compose network")]
    [SuppressMessage("Major Code Smell", "S1075:URIs should not be hardcoded", Justification = "Container-to-container address on the internal compose network: this is the wiring between services, not an environment-specific setting")]
    public Dictionary<string, McpServer> McpServers { get; set; } = new()
    {
        ["gallerydl"] = new McpServer
        {
            Command = "dotnet",
            Args = ["/opt/gallerydl-mcp/GalleryDl.McpServer.dll"],
            Env = new Dictionary<string, string?>
            {
                ["GalleryDlApi__BaseUrl"] = "http://gallerydl-webapi:8080",
                ["GalleryDlApi__MaxTake"] = "10",
                ["GalleryDlApi__AllowedPathPrefixes__0"] = Const.WorkspaceRootPlaceholder,
            },
        },
        ["filemcp"] = new McpServer
        {
            Command = "dotnet",
            Args = ["/opt/file-mcp/FileMcp.dll"],
            Env = new Dictionary<string, string?>
            {
                ["FileMove__AllowedSourcePatterns__0"] = $"^{Const.BrainDirPlaceholder}(/.*)?$",
                ["FileMove__AllowedSourcePatterns__1"] =
                    $"^{Const.WorkspaceRootPatternPlaceholder}/[^/]+/\\.turns/[^/]+/temp(/.*)?$",
                ["FileMove__AllowedTargetPatterns__0"] =
                    $"^{Const.WorkspaceRootPatternPlaceholder}/[^/]+/\\.turns/[^/]+/output(/.*)?$",
                ["FileMove__MaxFileAgeSeconds"] = "600",
            },
        },
        ["crawl4ai"] = new McpServer
        {
            Command = "dotnet",
            Args = ["/opt/crawl4ai-mcp/Crawl4AiMcp.dll"],
            // A hung page must not eat the whole prompt budget: the server's own HTTP timeout
            // fires first and returns a clean tool error, agy's timeout is only a backstop.
            TimeoutSeconds = 60,
            Env = new Dictionary<string, string?>
            {
                ["Crawl4Ai__BaseUrl"] = "http://crawl4ai:11235",
                ["Crawl4Ai__ApiToken"] = Const.Crawl4AiApiTokenPlaceholder,
                ["Crawl4Ai__TimeoutSeconds"] = "45",
                ["Crawl4Ai__AllowedOutputPatterns__0"] =
                    $"^{Const.WorkspaceRootPatternPlaceholder}/[^/]+/\\.turns/[^/]+/(output|temp)(/.*)?$",
            },
        },
        ["quickchart"] = new McpServer
        {
            Command = "dotnet",
            Args = ["/opt/quickchart-mcp/QuickChartMcp.dll"],
            Env = new Dictionary<string, string?>
            {
                ["QuickChart__BaseUrl"] = "http://quickchart:3400",
                ["QuickChart__AllowedOutputPatterns__0"] =
                    $"^{Const.WorkspaceRootPatternPlaceholder}/[^/]+/\\.turns/[^/]+/(output|temp)(/.*)?$",
            },
        },
        // Writes no files, so it needs no path allow-list; its state is per chat and lives in
        // the REST API behind it. The chat identity deliberately does NOT belong here: the
        // server reads it from TELEGRAM_CHAT_ID, which AcpSessionPool injects into each chat's
        // agy process and agy passes on to the MCP servers it spawns. Pinning it in this
        // env block would give every chat the same value — that is, one shared history.
        ["movieadvisor"] = new McpServer
        {
            Command = "dotnet",
            Args = ["/opt/movieadvisor-mcp/MovieAdvisor.McpServer.dll"],
            Env = new Dictionary<string, string?>
            {
                ["MovieAdvisorApi__BaseUrl"] = "http://movieadvisor-api:8080",
            },
        },
        // The only remote entry: web-search-plus-mcp (one web_search/web_extract pair over several
        // search providers with automatic failover) runs in the websearch-mcp sidecar behind an
        // mcp-proxy stdio->Streamable HTTP bridge, and agy connects to it over the compose
        // network. agy infers the transport from serverUrl, so there is no command/args/env - and
        // deliberately no provider API keys: those live in the sidecar's environment, and the
        // provider order in websearch-mcp.config.json mounted into it (see docker-compose*.yml).
        ["websearch"] = new McpServer
        {
            ServerUrl = "http://websearch-mcp:8000/mcp",
            TimeoutSeconds = 60,
        },
    };

    /// <summary>
    /// Which set of agy command-permission rules to write into settings.json.
    /// Accepted values (case-insensitive):
    /// <list type="bullet">
    /// <item><c>denyall</c> (default) — block every shell command by denying the
    /// <c>command(*)</c> verb. The agent has no legitimate
    /// use for the shell: file delivery goes through the filemcp MCP server.</item>
    /// <item><c>off</c> — no command rules at all, for local debugging only. Only the commands
    /// agy allows by its own defaults run then: about any other it asks, and Pacos refuses
    /// every permission request.</item>
    /// </list>
    /// </summary>
    public string AgyCommandRuleMode { get; set; } = "denyall";
}
