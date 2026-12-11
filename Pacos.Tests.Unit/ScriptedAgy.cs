using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

/// <summary>
/// Stands in for the agy executable: every process "started" through <see cref="Start"/> is a
/// <see cref="ScriptedAcpTransport"/> that completes the handshake and the session setup on its
/// own and hands each prompt to the script the test supplied.
/// </summary>
internal sealed class ScriptedAgy
{
    private readonly Func<int, JsonElement, IEnumerable<string>> _onPrompt;
    private readonly string _sessionResult = AcpWire.ReadCapture("session_new_result.json");

    /// <param name="onPrompt">
    /// Returns the lines to send for a <c>session/prompt</c> request, given the index of the
    /// process that received it (in start order).
    /// </param>
    public ScriptedAgy(Func<int, JsonElement, IEnumerable<string>> onPrompt)
    {
        _onPrompt = onPrompt;
    }

    public List<ScriptedAcpTransport> Processes { get; } = [];

    public List<IReadOnlyDictionary<string, string?>> Environments { get; } = [];

    public IAcpTransport Start(string workingDir, IReadOnlyDictionary<string, string?> environment)
    {
        var index = Processes.Count;
        var process = new ScriptedAcpTransport(request => Answer(index, request));

        Processes.Add(process);
        Environments.Add(environment);

        return process;
    }

    private IEnumerable<string> Answer(int index, JsonElement request)
    {
        return AcpWire.MethodOf(request) switch
        {
            "initialize" => [AcpWire.Result(request, """{"protocolVersion":1}""")],
            "session/new" => [AcpWire.Result(request, _sessionResult)],
            "session/prompt" => _onPrompt(index, request),
            "session/cancel" or null => [],
            _ => [AcpWire.Result(request)],
        };
    }
}
