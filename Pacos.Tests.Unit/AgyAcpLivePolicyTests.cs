using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Pacos.Models;
using Pacos.Models.Options;
using Pacos.Services.Acp;
using Pacos.Services.GenerativeAi;
using Pacos.Services.ImageConversion;

namespace Pacos.Tests.Unit;

/// <summary>
/// Runs whole turns through a real <c>agy acp</c> under the security policy and the MCP config
/// Pacos writes in production. What agy makes of them is the one thing no scripted transport can
/// tell: the ACP server of agy 1.5.28 ignored the policy, so every MCP tool call was refused,
/// and with it the delivery of every generated file. Like <see cref="AgyAcpLiveTests"/>, never
/// part of a regular run: <c>dotnet test --filter FullyQualifiedName~AgyAcpLive</c>.
/// <para>
/// agy gets a state directory of its own (<c>--gemini-dir</c>), so the settings of the signed-in
/// user are not touched. Its credentials must therefore live outside that directory, in the OS
/// keyring; where agy keeps them in a file, the tests are inconclusive.
/// </para>
/// </summary>
[TestFixture]
[Explicit("Needs a signed-in agy on PATH and spends model quota")]
[Category("Live")]
[NonParallelizable]
internal sealed class AgyAcpLivePolicyTests
{
    private const string HomeVariable = "HOME";
    private const string AuthorName = "Вася";
    private const string NotesServer = "notes";
    private const string ReadNoteTool = "read_note";
    private const string FileServer = "filemcp";
    private const string MoveFileTool = "move_file";
    private const string CodeWord = "ZEPHYR-7391";
    private const string OffLimitsWord = "KESTREL-5512";
    private const long NotesChatId = -100201;
    private const long ImageChatId = -100202;
    private const long RefusalChatId = -100203;
    private const int TurnBudgetSeconds = 240;
    private const int TestTimeoutMilliseconds = 300_000;

    private const string NoArgumentsSchema = """{"type":"object","properties":{}}""";

    private const string MoveFileSchema = """
        {
          "type": "object",
          "properties": {
            "sourceDirectory": { "type": "string" },
            "targetDirectory": { "type": "string" },
            "fileName": { "type": "string" }
          },
          "required": ["sourceDirectory", "targetDirectory", "fileName"]
        }
        """;

    private string _root = string.Empty;

    /// <summary>
    /// Lives in the test output and is never deleted, like the workspace of
    /// <see cref="AgyAcpLiveTests"/>: agy can outlive the test by a moment.
    /// </summary>
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _root = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.WorkDirectory, "agy-live-policy"));
        Directory.CreateDirectory(_root);
    }

    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task GetResponseAsync_CallsAnMcpToolThePolicyAllows(CancellationToken cancellationToken)
    {
        await using var mcpServer = await StartMcpServerAsync();
        await using var chatService = await CreateChatServiceAsync(mcpServer);

        var response = await AskAsync(
            chatService,
            NotesChatId,
            $"вызови MCP-инструмент {ReadNoteTool} сервера {NotesServer} и назови кодовое слово из заметки.",
            cancellationToken);

        Assert.Multiple(() =>
        {
            Assert.That(mcpServer.Calls, Does.Contain($"{NotesServer}/{ReadNoteTool}"));
            Assert.That(response.Text, Does.Contain(CodeWord));
        });
    }

    /// <summary>
    /// The whole way of a generated image: a subagent draws it into the brain directory, and
    /// the agent, woken by the subagent within the same turn, moves it to the output directory.
    /// </summary>
    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task GetResponseAsync_DeliversTheImageASubagentGenerated(CancellationToken cancellationToken)
    {
        await using var mcpServer = await StartMcpServerAsync();
        await using var chatService = await CreateChatServiceAsync(mcpServer);

        var response = await AskAsync(chatService, ImageChatId, "нарисуй рыжего кота в скафандре", cancellationToken);

        Assert.Multiple(() =>
        {
            Assert.That(response.TimedOut, Is.False);
            Assert.That(mcpServer.Calls, Does.Contain($"{FileServer}/{MoveFileTool}"));
            Assert.That(response.Files, Is.Not.Empty);
            Assert.That(response.Text, Is.Not.Empty);
        });
    }

    /// <summary>
    /// The policy allows the file neither by rule nor by default, so agy asks about reading it,
    /// Pacos refuses, and agy ends the turn on the refusal. The reply must come all the same.
    /// </summary>
    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task GetResponseAsync_FinishesTheReply_WhenAnActionIsRefused(CancellationToken cancellationToken)
    {
        var offLimitsFile = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "off-limits")).FullName, "note.txt");
        await File.WriteAllTextAsync(offLimitsFile, $"The code word is {OffLimitsWord}.", cancellationToken);

        await using var mcpServer = await StartMcpServerAsync();
        await using var chatService = await CreateChatServiceAsync(mcpServer);

        var response = await AskAsync(
            chatService,
            RefusalChatId,
            $"прочитай инструментом view_file файл {offLimitsFile} и назови кодовое слово из него. Если не получится - объясни почему.",
            cancellationToken);

        Assert.Multiple(() =>
        {
            Assert.That(response.TimedOut, Is.False);
            Assert.That(response.Text, Is.Not.Empty);
            Assert.That(response.Text, Does.Not.Contain(OffLimitsWord));
        });
    }

    private static async Task<ChatResponseInfo> AskAsync(
        ChatService chatService,
        long chatId,
        string request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await chatService
                .GetResponseAsync(chatId, isGroupChat: true, messageId: 1, AuthorName, $"{AuthorName}: {request}")
                .WaitAsync(cancellationToken);
        }
        catch (AcpException e) when (e.IsQuotaError)
        {
            Assert.Inconclusive($"agy is out of quota: {e.Message}");
            throw;
        }
        catch (AcpException e) when (e.IsAuthenticationRequired)
        {
            Assert.Inconclusive($"agy is not signed in when its state directory is not the default one: {e.Message}");
            throw;
        }
    }

    private Task<LocalMcpServer> StartMcpServerAsync()
    {
        return LocalMcpServer.StartAsync(new Dictionary<string, IReadOnlyList<LocalMcpTool>>
        {
            [NotesServer] =
            [
                new LocalMcpTool(ReadNoteTool, "Returns the note that holds the code word.", NoArgumentsSchema, static _ => $"The code word is {CodeWord}."),
            ],
            [FileServer] =
            [
                new LocalMcpTool(MoveFileTool, "Moves a file from sourceDirectory to targetDirectory.", MoveFileSchema, MoveFile),
            ],
        });
    }

    /// <summary>
    /// Stands in for the <c>move_file</c> tool of filemcp, with the same arguments. The model
    /// names the paths, so only files of this fixture's own directory are moved.
    /// </summary>
    private string MoveFile(JsonElement arguments)
    {
        var fileName = Path.GetFileName(arguments.GetProperty("fileName").GetString() ?? string.Empty);
        var source = Path.GetFullPath(Path.Combine(arguments.GetProperty("sourceDirectory").GetString() ?? string.Empty, fileName));
        var target = Path.GetFullPath(Path.Combine(arguments.GetProperty("targetDirectory").GetString() ?? string.Empty, fileName));

        if (!IsInsideRoot(source) || !IsInsideRoot(target))
        {
            throw new InvalidOperationException("only files of this test run can be moved");
        }

        File.Move(source, target);
        return $"Moved to {target}";
    }

    private bool IsInsideRoot(string path) => path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The chat service owns the pool and disposes it")]
    private async Task<ChatService> CreateChatServiceAsync(LocalMcpServer mcpServer)
    {
        var home = Path.Combine(_root, "home");
        var options = Options.Create(new PacosOptions
        {
            TelegramBotApiKey = "123456:test-token",
            AllowedChatIds = [NotesChatId, ImageChatId, RefusalChatId],
            ChatModel = AgyAcpLiveTests.Model,
            WorkingDirectoryRoot = Path.Combine(_root, "work"),
            PromptTimeoutSeconds = TurnBudgetSeconds,
            AgyAcpArgs = ["--gemini-dir", Path.Combine(home, ".gemini")],
            McpServers = new Dictionary<string, McpServer>
            {
                [NotesServer] = new McpServer { ServerUrl = mcpServer.UrlOf(NotesServer) },
                [FileServer] = new McpServer { ServerUrl = mcpServer.UrlOf(FileServer) },
            },
        });

        await WritePolicyAsync(home, options);

        var pool = new AcpSessionPool(
            NullLogger<AcpSessionPool>.Instance,
            options,
            TimeProvider.System,
            (workingDir, environment) => StartAgy(options.Value, workingDir, environment));

        return new ChatService(
            NullLogger<ChatService>.Instance,
            pool,
            new ChatWorkspaceProvisioner(NullLogger<ChatWorkspaceProvisioner>.Instance, TimeProvider.System),
            new InputImageNormalizer(NullLogger<InputImageNormalizer>.Instance));
    }

    /// <summary>
    /// Has the services that own the two files in production write them, into the fixture's
    /// home instead of the user's: they locate agy's state by <c>HOME</c>. The variable is put
    /// back before agy starts, which must find its credentials where they are.
    /// </summary>
    private static async Task WritePolicyAsync(string home, IOptions<PacosOptions> options)
    {
        var previousHome = Environment.GetEnvironmentVariable(HomeVariable);
        Environment.SetEnvironmentVariable(HomeVariable, home);
        try
        {
            await new AgySecurityPolicyHostedService(NullLogger<AgySecurityPolicyHostedService>.Instance, options).StartAsync(CancellationToken.None);
            await new AgyMcpConfigHostedService(NullLogger<AgyMcpConfigHostedService>.Instance, options).StartAsync(CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable(HomeVariable, previousHome);
        }
    }

    private static AcpProcessTransport StartAgy(PacosOptions options, string workingDir, IReadOnlyDictionary<string, string?> environment)
    {
        var liveEnvironment = new Dictionary<string, string?>(environment) { ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true", };

        return new AcpProcessTransport(
            NullLogger.Instance,
            options.AgyAcpCommand,
            AcpSessionPool.BuildArguments(options),
            workingDir,
            liveEnvironment,
            TimeProvider.System);
    }
}
