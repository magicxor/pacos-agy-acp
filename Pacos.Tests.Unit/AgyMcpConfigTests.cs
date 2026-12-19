using System.Text.Json.Nodes;
using Pacos.Constants;
using Pacos.Models;
using Pacos.Models.Options;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgyMcpConfigTests
{
    private const string WorkspaceRoot = "/tmp/pacos-agy";

    private const string BrainDir = "/home/agent/.gemini/antigravity-cli/brain";

    private const string ApiToken = "test-crawl4ai-token";

    private static readonly string[] ExpectedGalleryDlArgs = ["/opt/gallerydl-mcp/GalleryDl.McpServer.dll"];

    private static readonly string[] ExpectedFileMcpArgs = ["/opt/file-mcp/FileMcp.dll"];

    private static readonly string[] ExpectedCrawl4AiArgs = ["/opt/crawl4ai-mcp/Crawl4AiMcp.dll"];

    private static readonly string[] ExpectedQuickChartArgs = ["/opt/quickchart-mcp/QuickChartMcp.dll"];

    private static PacosOptions CreateOptions() => new()
    {
        TelegramBotApiKey = "123:abc",
        AllowedChatIds = [1],
        ChatModel = "test-model",
    };

    private static JsonObject GetServer(string json, string name)
    {
        var servers = JsonNode.Parse(json)?["mcpServers"]?.AsObject()
                      ?? throw new InvalidOperationException("mcpServers object is missing");
        return servers[name]?.AsObject()
               ?? throw new InvalidOperationException($"server '{name}' is missing");
    }

    [Test]
    public void BuildConfigJson_DefaultGalleryDlServer_MatchesAgyOnDiskFormat()
    {
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var gallerydl = GetServer(json, "gallerydl");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(gallerydl["command"]?.GetValue<string>(), Is.EqualTo("dotnet"));
            Assert.That(
                gallerydl["args"]?.AsArray().Select(node => node?.GetValue<string>()),
                Is.EqualTo(ExpectedGalleryDlArgs));
            Assert.That(
                gallerydl["env"]?["GalleryDlApi__BaseUrl"]?.GetValue<string>(),
                Is.EqualTo("http://gallerydl-webapi:8080"));
            Assert.That(gallerydl["env"]?["GalleryDlApi__MaxTake"]?.GetValue<string>(), Is.EqualTo("10"));

            // The image build empties the shipped AllowedPathPrefixes default, so a single
            // index-0 override fully defines the allow-list; no other indexes may appear.
            Assert.That(
                gallerydl["env"]?["GalleryDlApi__AllowedPathPrefixes__0"]?.GetValue<string>(),
                Is.EqualTo(WorkspaceRoot));
            Assert.That(
                gallerydl["env"]?.AsObject().ContainsKey("GalleryDlApi__AllowedPathPrefixes__1"),
                Is.False);

            // agy's own on-disk format for stdio entries is bare command/args/env:
            // no "type", "headers", "envFile" or "url" members may appear.
            Assert.That(gallerydl.ContainsKey("type"), Is.False);
            Assert.That(gallerydl.ContainsKey("headers"), Is.False);
            Assert.That(gallerydl.ContainsKey("envFile"), Is.False);
            Assert.That(gallerydl.ContainsKey("url"), Is.False);

            // Downloads can legitimately be slow, so gallerydl keeps agy's default tool timeout.
            Assert.That(gallerydl.ContainsKey("timeoutSeconds"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_DefaultFileMcpServer_MatchesAgyOnDiskFormat()
    {
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var filemcp = GetServer(json, "filemcp");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filemcp["command"]?.GetValue<string>(), Is.EqualTo("dotnet"));
            Assert.That(
                filemcp["args"]?.AsArray().Select(node => node?.GetValue<string>()),
                Is.EqualTo(ExpectedFileMcpArgs));

            // The sources are pinned to the (regex-escaped) brain staging dir and the chat's
            // temp dir, and the target to the chat's output dir under the workspace root; the
            // baked appsettings.json empties the arrays so these overrides fully define each side.
            Assert.That(
                filemcp["env"]?["FileMove__AllowedSourcePatterns__0"]?.GetValue<string>(),
                Is.EqualTo("^/home/agent/\\.gemini/antigravity-cli/brain(/.*)?$"));
            Assert.That(
                filemcp["env"]?["FileMove__AllowedSourcePatterns__1"]?.GetValue<string>(),
                Is.EqualTo($"^{WorkspaceRoot}/[^/]+/temp(/.*)?$"));
            Assert.That(
                filemcp["env"]?["FileMove__AllowedTargetPatterns__0"]?.GetValue<string>(),
                Is.EqualTo($"^{WorkspaceRoot}/[^/]+/output(/.*)?$"));
            Assert.That(
                filemcp["env"]?.AsObject().ContainsKey("FileMove__AllowedSourcePatterns__2"),
                Is.False);
            Assert.That(
                filemcp["env"]?.AsObject().ContainsKey("FileMove__AllowedTargetPatterns__1"),
                Is.False);
            Assert.That(filemcp["env"]?["FileMove__MaxFileAgeSeconds"]?.GetValue<string>(), Is.EqualTo("600"));

            // agy's own on-disk format for stdio entries is bare command/args/env:
            // no "type", "headers", "envFile" or "url" members may appear.
            Assert.That(filemcp.ContainsKey("type"), Is.False);
            Assert.That(filemcp.ContainsKey("headers"), Is.False);
            Assert.That(filemcp.ContainsKey("envFile"), Is.False);
            Assert.That(filemcp.ContainsKey("url"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_DefaultCrawl4AiServer_MatchesAgyOnDiskFormat()
    {
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var crawl4ai = GetServer(json, "crawl4ai");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(crawl4ai["command"]?.GetValue<string>(), Is.EqualTo("dotnet"));
            Assert.That(
                crawl4ai["args"]?.AsArray().Select(node => node?.GetValue<string>()),
                Is.EqualTo(ExpectedCrawl4AiArgs));

            // Backend URL points at the crawl4ai sidecar on the internal compose network.
            Assert.That(
                crawl4ai["env"]?["Crawl4Ai__BaseUrl"]?.GetValue<string>(),
                Is.EqualTo("http://crawl4ai:11235"));

            // The bearer-token placeholder is substituted with the configured Crawl4AiApiToken.
            Assert.That(
                crawl4ai["env"]?["Crawl4Ai__ApiToken"]?.GetValue<string>(),
                Is.EqualTo(ApiToken));

            // Writes are constrained to the chat's output and temp dirs; the baked
            // appsettings.json empties the array so a single index-0 override fully defines the
            // allow-list (no index 1).
            Assert.That(
                crawl4ai["env"]?["Crawl4Ai__AllowedOutputPatterns__0"]?.GetValue<string>(),
                Is.EqualTo($"^{WorkspaceRoot}/[^/]+/(output|temp)(/.*)?$"));
            Assert.That(
                crawl4ai["env"]?.AsObject().ContainsKey("Crawl4Ai__AllowedOutputPatterns__1"),
                Is.False);

            // The server's HTTP timeout must fire before agy's per-server tool-call timeout so a
            // hung page surfaces as a clean tool error instead of an agy-side abort.
            Assert.That(crawl4ai["env"]?["Crawl4Ai__TimeoutSeconds"]?.GetValue<string>(), Is.EqualTo("45"));
            Assert.That(crawl4ai["timeoutSeconds"]?.GetValue<int>(), Is.EqualTo(60));

            // agy's own on-disk format for stdio entries is bare command/args/env:
            // no "type", "headers", "envFile" or "url" members may appear.
            Assert.That(crawl4ai.ContainsKey("type"), Is.False);
            Assert.That(crawl4ai.ContainsKey("headers"), Is.False);
            Assert.That(crawl4ai.ContainsKey("envFile"), Is.False);
            Assert.That(crawl4ai.ContainsKey("url"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_DefaultQuickChartServer_MatchesAgyOnDiskFormat()
    {
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var quickchart = GetServer(json, "quickchart");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(quickchart["command"]?.GetValue<string>(), Is.EqualTo("dotnet"));
            Assert.That(
                quickchart["args"]?.AsArray().Select(node => node?.GetValue<string>()),
                Is.EqualTo(ExpectedQuickChartArgs));

            // Backend URL points at the quickchart sidecar on the internal compose network.
            Assert.That(
                quickchart["env"]?["QuickChart__BaseUrl"]?.GetValue<string>(),
                Is.EqualTo("http://quickchart:3400"));

            // Self-hosted QuickChart requires no API key, so no key override may appear.
            Assert.That(
                quickchart["env"]?.AsObject().ContainsKey("QuickChart__ApiKey"),
                Is.False);

            // Writes are constrained to the chat's output and temp dirs; the baked
            // appsettings.json empties the array so a single index-0 override fully defines the
            // allow-list (no index 1).
            Assert.That(
                quickchart["env"]?["QuickChart__AllowedOutputPatterns__0"]?.GetValue<string>(),
                Is.EqualTo($"^{WorkspaceRoot}/[^/]+/(output|temp)(/.*)?$"));
            Assert.That(
                quickchart["env"]?.AsObject().ContainsKey("QuickChart__AllowedOutputPatterns__1"),
                Is.False);

            // agy's own on-disk format for stdio entries is bare command/args/env:
            // no "type", "headers", "envFile" or "url" members may appear.
            Assert.That(quickchart.ContainsKey("type"), Is.False);
            Assert.That(quickchart.ContainsKey("headers"), Is.False);
            Assert.That(quickchart.ContainsKey("envFile"), Is.False);
            Assert.That(quickchart.ContainsKey("url"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_FileMcpTargetPattern_RegexEscapesConfigurableWorkspaceRoot()
    {
        // A user-configured WorkingDirectoryRoot may contain regex metacharacters; they must be
        // escaped inside the FileMove target regex, yet left raw in gallerydl's literal prefix.
        const string root = "/srv/p.g+1";
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, root, BrainDir, ApiToken);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                GetServer(json, "filemcp")["env"]?["FileMove__AllowedTargetPatterns__0"]?.GetValue<string>(),
                Is.EqualTo(@"^/srv/p\.g\+1/[^/]+/output(/.*)?$"));
            Assert.That(
                GetServer(json, "filemcp")["env"]?["FileMove__AllowedSourcePatterns__1"]?.GetValue<string>(),
                Is.EqualTo(@"^/srv/p\.g\+1/[^/]+/temp(/.*)?$"));
            Assert.That(
                GetServer(json, "gallerydl")["env"]?["GalleryDlApi__AllowedPathPrefixes__0"]?.GetValue<string>(),
                Is.EqualTo(root));
        }
    }

    [Test]
    public void ResolveRoot_TrimsTrailingSeparatorSoTargetPatternHasNoDoubleSlash()
    {
        // A configured root with a trailing separator must not leak a doubled separator into
        // the FileMove target regex (which would never match the real output path).
        var options = CreateOptions();
        options.WorkingDirectoryRoot = "/data/work/";

        var root = AcpSessionPool.ResolveRoot(options);
        var json = AgyMcpConfigHostedService.BuildConfigJson(options.McpServers, root, BrainDir, ApiToken);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root, Is.EqualTo("/data/work"));
            Assert.That(
                GetServer(json, "filemcp")["env"]?["FileMove__AllowedTargetPatterns__0"]?.GetValue<string>(),
                Is.EqualTo(@"^/data/work/[^/]+/output(/.*)?$"));
        }
    }

    /// <summary>
    /// The directories of a turn are spelled out twice: where <see cref="TempWorkspace"/>
    /// creates them, and in the patterns the file servers check a path against. Should the two
    /// part, every file the agent delivers is refused. The directories of the layout before -
    /// one set per turn - must be refused: a file moved there is never collected or found.
    /// </summary>
    [Test]
    public void BuildConfigJson_AllowsTheDirectoriesATurnHandsTheAgent_AndNoDirectoryOfATurnsOwn()
    {
        const string chatId = "-100123";
        var testRoot = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        var chatWorkingDir = Path.Combine(testRoot, chatId);
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var moveTarget = PatternOf(json, "filemcp", "FileMove__AllowedTargetPatterns__0");
        var moveSource = PatternOf(json, "filemcp", "FileMove__AllowedSourcePatterns__1");
        var chartOutput = PatternOf(json, "quickchart", "QuickChart__AllowedOutputPatterns__0");
        var crawlOutput = PatternOf(json, "crawl4ai", "Crawl4Ai__AllowedOutputPatterns__0");

        try
        {
            using var workspace = TempWorkspace.Create(chatWorkingDir);
            var outputDirectory = UnderTheWorkspaceRoot(workspace.OutputDirectory);
            var tempDirectory = UnderTheWorkspaceRoot(workspace.TempDirectory);
            var outputDirectoryOfATurn = $"{WorkspaceRoot}/{chatId}/.turns/abc/output";
            var tempDirectoryOfATurn = $"{WorkspaceRoot}/{chatId}/.turns/abc/temp";

            using (Assert.EnterMultipleScope())
            {
                Assert.That(outputDirectory, Is.EqualTo($"{WorkspaceRoot}/{chatId}/output"));
                Assert.That(tempDirectory, Is.EqualTo($"{WorkspaceRoot}/{chatId}/temp"));
                Assert.That(outputDirectory, Does.Match(moveTarget).And.Match(chartOutput).And.Match(crawlOutput));
                Assert.That(tempDirectory, Does.Match(moveSource).And.Match(chartOutput).And.Match(crawlOutput));
                Assert.That(tempDirectory, Does.Not.Match(moveTarget));
                Assert.That(outputDirectory, Does.Not.Match(moveSource));
                Assert.That(outputDirectoryOfATurn, Does.Not.Match(moveTarget).And.Not.Match(chartOutput).And.Not.Match(crawlOutput));
                Assert.That(tempDirectoryOfATurn, Does.Not.Match(moveSource).And.Not.Match(chartOutput).And.Not.Match(crawlOutput));
            }
        }
        finally
        {
            Directory.Delete(testRoot, recursive: true);
        }

        string UnderTheWorkspaceRoot(string directory)
        {
            return $"{WorkspaceRoot}/{chatId}/{Path.GetRelativePath(chatWorkingDir, directory).Replace('\\', '/')}";
        }
    }

    private static string PatternOf(string json, string server, string variable)
    {
        return GetServer(json, server)["env"]?[variable]?.GetValue<string>()
               ?? throw new InvalidOperationException($"'{variable}' of server '{server}' is missing");
    }

    [Test]
    public void BuildConfigJson_DefaultWebSearchServer_MatchesAgyRemoteFormat()
    {
        var json = AgyMcpConfigHostedService.BuildConfigJson(CreateOptions().McpServers, WorkspaceRoot, BrainDir, ApiToken);
        var websearch = GetServer(json, "websearch");

        using (Assert.EnterMultipleScope())
        {
            // The aggregator sits in the websearch-mcp sidecar behind a stdio->Streamable HTTP
            // gateway; agy reaches it over the internal compose network.
            Assert.That(websearch["serverUrl"]?.GetValue<string>(), Is.EqualTo("http://websearch-mcp:8000/mcp"));
            Assert.That(websearch["timeoutSeconds"]?.GetValue<int>(), Is.EqualTo(60));

            // agy's remote format is serverUrl (+ optional headers) only: no command/args/env, no
            // "type" (the transport is inferred from the URL) and neither of the legacy url/httpUrl
            // spellings, which agy rejects. The provider API keys must never end up in this file.
            Assert.That(websearch.ContainsKey("command"), Is.False);
            Assert.That(websearch.ContainsKey("args"), Is.False);
            Assert.That(websearch.ContainsKey("env"), Is.False);
            Assert.That(websearch.ContainsKey("headers"), Is.False);
            Assert.That(websearch.ContainsKey("type"), Is.False);
            Assert.That(websearch.ContainsKey("url"), Is.False);
            Assert.That(websearch.ContainsKey("httpUrl"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_RemoteServerWithHeaders_EmitsServerUrlAndHeadersOnly()
    {
        var servers = new Dictionary<string, McpServer>
        {
            ["remote"] = new()
            {
                ServerUrl = "https://example.com/mcp",
                Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer token" },
            },
        };

        var remote = GetServer(AgyMcpConfigHostedService.BuildConfigJson(servers, WorkspaceRoot, BrainDir, ApiToken), "remote");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(remote["serverUrl"]?.GetValue<string>(), Is.EqualTo("https://example.com/mcp"));
            Assert.That(remote["headers"]?["Authorization"]?.GetValue<string>(), Is.EqualTo("Bearer token"));
            Assert.That(remote.ContainsKey("type"), Is.False);
            Assert.That(remote.ContainsKey("url"), Is.False);
            Assert.That(remote.ContainsKey("command"), Is.False);
        }
    }

    [Test]
    public void BuildConfigJson_WorkspaceRootPlaceholder_SubstitutesWithoutMutatingSource()
    {
        var mcpServers = CreateOptions().McpServers;

        var json = AgyMcpConfigHostedService.BuildConfigJson(mcpServers, "/data/work", BrainDir, ApiToken);
        var env = GetServer(json, "gallerydl")["env"];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                env?["GalleryDlApi__AllowedPathPrefixes__0"]?.GetValue<string>(),
                Is.EqualTo("/data/work"));
            Assert.That(
                env?["GalleryDlApi__BaseUrl"]?.GetValue<string>(),
                Is.EqualTo("http://gallerydl-webapi:8080"));
            Assert.That(
                mcpServers["gallerydl"].Env?["GalleryDlApi__AllowedPathPrefixes__0"],
                Is.EqualTo(Const.WorkspaceRootPlaceholder));
        }
    }
}
