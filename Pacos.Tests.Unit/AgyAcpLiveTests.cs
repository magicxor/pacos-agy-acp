using Microsoft.Extensions.Logging.Abstractions;
using Pacos.Models.Options;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

/// <summary>
/// Drives a real <c>agy acp</c>: the checks the scripted transport cannot make, because they
/// depend on what the installed agy actually does. Never part of a regular run — it needs a
/// signed-in agy on PATH and spends model quota. Run it after bumping AGY_VERSION:
/// <c>dotnet test --filter FullyQualifiedName~AgyAcpLiveTests</c>. The model comes from
/// <c>PACOS_LIVE_TEST_MODEL</c> (an id or a label from <c>agy models</c>).
/// </summary>
[TestFixture]
[Explicit("Needs a signed-in agy on PATH and spends model quota")]
[Category("Live")]
[NonParallelizable]
internal sealed class AgyAcpLiveTests
{
    private const string ModelVariable = "PACOS_LIVE_TEST_MODEL";
    private const string DefaultModel = "gemini-4-hydrogen-low";
    private const int TestTimeoutMilliseconds = 240_000;

    private static readonly AgyTurnTimeouts Timeouts = AgyTurnTimeouts.FromBudget(120);

    private string _workingDir = string.Empty;

    internal static string Model => Environment.GetEnvironmentVariable(ModelVariable) is { Length: > 0 } model
        ? model
        : DefaultModel;

    /// <summary>
    /// The workspace lives in the test output and is never deleted: an MCP server that agy
    /// started can outlive it by several seconds, and on Windows a directory that is still
    /// some process's working directory cannot be removed.
    /// </summary>
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _workingDir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "agy-live-workspace");
        Directory.CreateDirectory(_workingDir);
    }

    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task OpenAsync_CreatesASessionOnTheRequestedModel(CancellationToken cancellationToken)
    {
        await using var transport = CreateTransport();
        await using var connection = Connect(transport);

        await connection.InitializeAsync(cancellationToken);
        var session = await AcpSessionSetup.OpenAsync(connection, _workingDir, Model, canAuthenticateWithGeminiApiKey: false, cancellationToken);

        Assert.Multiple(() =>
        {
            Assert.That(session.SessionId, Is.Not.Empty);
            Assert.That(session.AvailableModels, Is.Not.Empty);
            Assert.That(connection.IsAlive, Is.True);
        });
    }

    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task OpenAsync_ReportsAModelAgyDoesNotOffer(CancellationToken cancellationToken)
    {
        await using var transport = CreateTransport();
        await using var connection = Connect(transport);

        await connection.InitializeAsync(cancellationToken);
        var exception = Assert.ThrowsAsync<AgyModelNotAvailableException>(() =>
            AcpSessionSetup.OpenAsync(connection, _workingDir, "no-such-model", canAuthenticateWithGeminiApiKey: false, cancellationToken));

        Assert.That(exception.Message, Does.Contain("Available:").And.Not.Contain("(agy listed none)"));
    }

    /// <summary>
    /// With quota left the reply must come back as text. Without, the failure must surface as
    /// a quota error — the one case in which the text agy sends is not a reply
    /// (see <see cref="AgyErrorNotice"/>); the test is then inconclusive rather than passed.
    /// </summary>
    [Test]
    [CancelAfter(TestTimeoutMilliseconds)]
    public async Task PromptAsync_ReturnsTheReply_OrRecognizesAnExhaustedQuota(CancellationToken cancellationToken)
    {
        await using var transport = CreateTransport();
        await using var connection = Connect(transport);

        await connection.InitializeAsync(cancellationToken);
        var session = await AcpSessionSetup.OpenAsync(connection, _workingDir, Model, canAuthenticateWithGeminiApiKey: false, cancellationToken);

        AcpPromptResult result;
        try
        {
            result = await connection.PromptAsync(session.SessionId, "Reply with exactly one word: PONG", Timeouts, cancellationToken);
        }
        catch (AcpException e) when (e.IsQuotaError)
        {
            Assert.Inconclusive($"agy is out of quota, and Pacos recognized it as a quota error: {e.Message}");
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.Text, Does.Contain("PONG").IgnoreCase);
        });
    }

    /// <summary>
    /// The real clock: a fake one would never let the handshake and turn deadlines pass.
    /// </summary>
    private static AcpConnection Connect(AcpProcessTransport transport)
    {
        var connection = new AcpConnection(NullLogger.Instance, transport, TimeProvider.System);
        connection.Start();
        return connection;
    }

    private AcpProcessTransport CreateTransport()
    {
        var options = new PacosOptions
        {
            TelegramBotApiKey = "123456:test-token",
            AllowedChatIds = [-100111],
            ChatModel = Model,
        };
        var environment = new Dictionary<string, string?> { ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true", };

        return new AcpProcessTransport(
            NullLogger.Instance,
            options.AgyAcpCommand,
            AcpSessionPool.BuildArguments(options),
            _workingDir,
            environment,
            TimeProvider.System);
    }
}
