using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

/// <summary>
/// An in-memory stand-in for the <c>agy acp</c> process: records every message the client
/// sends and answers it with the lines a script returns for it, delivered before the send
/// completes.
/// </summary>
internal sealed class ScriptedAcpTransport : IAcpTransport
{
    private readonly Func<JsonElement, IEnumerable<string>> _script;
    private readonly List<JsonElement> _sent = [];
    private readonly Lock _gate = new();

    private Func<string, CancellationToken, Task>? _onLineAsync;
    private Action? _onClosed;
    private volatile bool _alive;

    public ScriptedAcpTransport(Func<JsonElement, IEnumerable<string>> script)
    {
        _script = script;
    }

    public bool IsAlive => _alive;

    /// <summary>
    /// Selects the messages whose send never completes on its own, as when agy has stopped
    /// reading its input and the pipe to it is full. Such a send ends only by cancellation.
    /// </summary>
    public Func<JsonElement, bool>? BlocksSend { get; init; }

    public IReadOnlyList<JsonElement> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    public IReadOnlyList<string?> SentMethods => [.. Sent.Select(AcpWire.MethodOf)];

    public void Start(Func<string, CancellationToken, Task> onLineAsync, Action onClosed)
    {
        _onLineAsync = onLineAsync;
        _onClosed = onClosed;
        _alive = true;
    }

    public async Task SendLineAsync(string line, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(line);
        var message = document.RootElement.Clone();

        lock (_gate)
        {
            _sent.Add(message);
        }

        if (BlocksSend?.Invoke(message) == true)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        foreach (var reply in _script(message))
        {
            await ReceiveAsync(reply);
        }
    }

    /// <summary>
    /// Delivers a line to the client as if agy had written it.
    /// </summary>
    public Task ReceiveAsync(string line)
    {
        return _onLineAsync is null
            ? throw new InvalidOperationException("The transport has not been started")
            : _onLineAsync(line, CancellationToken.None);
    }

    /// <summary>
    /// Simulates agy exiting.
    /// </summary>
    public void Close()
    {
        _alive = false;
        _onClosed?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        _alive = false;
        return ValueTask.CompletedTask;
    }
}
