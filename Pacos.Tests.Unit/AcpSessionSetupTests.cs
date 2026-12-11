using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AcpSessionSetupTests
{
    private const string WorkingDir = "/work/123";
    private const string Model = "Gemini 4 Hydrogen (High)";

    private const string NewSession = "session/new";
    private const string SetMode = "session/set_mode";
    private const string SetConfigOption = "session/set_config_option";
    private const string Authenticate = "authenticate";

    [Test]
    public async Task OpenAsync_PinsTheModeAndTheModelOfTheNewSession()
    {
        await using var transport = new ScriptedAcpTransport(Agy());
        await using var connection = Connect(transport);

        var session = await AcpSessionSetup.OpenAsync(connection, WorkingDir, Model, canAuthenticateWithGeminiApiKey: false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(session.SessionId, Is.EqualTo(AcpWire.SessionId));
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { NewSession, SetMode, SetConfigOption }));
            Assert.That(ParamOf(transport.Sent[1], "sessionId"), Is.EqualTo(AcpWire.SessionId));
            Assert.That(ParamOf(transport.Sent[1], "modeId"), Is.EqualTo("accept-edits"));
            Assert.That(ParamOf(transport.Sent[2], "sessionId"), Is.EqualTo(AcpWire.SessionId));
            Assert.That(ParamOf(transport.Sent[2], "configId"), Is.EqualTo("model"));
            Assert.That(ParamOf(transport.Sent[2], "value"), Is.EqualTo(Model));
        });
    }

    [Test]
    public async Task OpenAsync_SignsInWithTheApiKey_WhenAgyRequiresAuthentication()
    {
        var isAuthenticated = false;
        await using var transport = new ScriptedAcpTransport(Agy(request =>
        {
            switch (AcpWire.MethodOf(request))
            {
                case Authenticate:
                    isAuthenticated = true;
                    return AcpWire.Result(request);
                case NewSession when !isAuthenticated:
                    return AcpWire.Error(request, -32000, "Authentication required");
                default:
                    return null;
            }
        }));
        await using var connection = Connect(transport);

        await AcpSessionSetup.OpenAsync(connection, WorkingDir, Model, canAuthenticateWithGeminiApiKey: true, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { NewSession, Authenticate, NewSession, SetMode, SetConfigOption }));
            Assert.That(ParamOf(transport.Sent[1], "methodId"), Is.EqualTo("gemini-api-key"));
        });
    }

    [Test]
    public async Task OpenAsync_DoesNotSignIn_WithoutAnApiKey()
    {
        await using var transport = new ScriptedAcpTransport(Agy(static request => AcpWire.MethodOf(request) == NewSession
            ? AcpWire.Error(request, -32000, "Authentication required")
            : null));
        await using var connection = Connect(transport);

        var exception = Assert.ThrowsAsync<AcpException>(() =>
            AcpSessionSetup.OpenAsync(connection, WorkingDir, Model, canAuthenticateWithGeminiApiKey: false, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception.IsAuthenticationRequired, Is.True);
            Assert.That(transport.SentMethods, Is.EqualTo(new[] { NewSession }));
        });
    }

    /// <summary>
    /// A session that could not be put into accept-edits must not be handed out: it would run
    /// in whatever mode agy started it in.
    /// </summary>
    [Test]
    public async Task OpenAsync_Fails_WhenTheModeCannotBeSet()
    {
        await using var transport = new ScriptedAcpTransport(Agy(static request => AcpWire.MethodOf(request) == SetMode
            ? AcpWire.Error(request, -32602, "Unknown mode: accept-edits")
            : null));
        await using var connection = Connect(transport);

        Assert.ThrowsAsync<AcpException>(() =>
            AcpSessionSetup.OpenAsync(connection, WorkingDir, Model, canAuthenticateWithGeminiApiKey: false, CancellationToken.None));

        Assert.That(transport.SentMethods, Is.EqualTo(new[] { NewSession, SetMode }));
    }

    [Test]
    public async Task OpenAsync_NamesTheOfferedModels_WhenAgyDoesNotOfferTheConfiguredOne()
    {
        await using var transport = new ScriptedAcpTransport(Agy(static request => AcpWire.MethodOf(request) == SetConfigOption
            ? AcpWire.Error(request, -32602, "Unknown model ID: Gemini 3.5 Flash (High)")
            : null));
        await using var connection = Connect(transport);

        var exception = Assert.ThrowsAsync<AgyModelNotAvailableException>(() =>
            AcpSessionSetup.OpenAsync(connection, WorkingDir, "Gemini 3.5 Flash (High)", canAuthenticateWithGeminiApiKey: false, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception.Message, Does.Contain("'Gemini 3.5 Flash (High)'"));
            Assert.That(exception.Message, Does.Contain("Gemini 4 Hydrogen (High) [gemini-4-hydrogen-high]"));
            Assert.That(exception.Message, Does.Contain("Claude Sonnet 5.5 (Medium) [claude-sonnet-5-5-medium]"));
        });
    }

    /// <summary>
    /// An agy that creates the captured session and accepts every other request, except where
    /// <paramref name="overrides"/> returns a line of its own.
    /// </summary>
    private static Func<JsonElement, IEnumerable<string>> Agy(Func<JsonElement, string?>? overrides = null)
    {
        var capturedSession = AcpWire.ReadCapture("session_new_result.json");

        return request =>
        {
            if (overrides?.Invoke(request) is { } line)
            {
                return [line];
            }

            return AcpWire.MethodOf(request) == NewSession
                ? [AcpWire.Result(request, capturedSession)]
                : [AcpWire.Result(request)];
        };
    }

    private static string? ParamOf(JsonElement request, string name) => request.GetProperty("params").GetProperty(name).GetString();

    private static AcpConnection Connect(ScriptedAcpTransport transport)
    {
        var connection = new AcpConnection(NullLogger.Instance, transport, new FakeTimeProvider());
        connection.Start();
        return connection;
    }
}
