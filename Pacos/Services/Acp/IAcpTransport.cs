namespace Pacos.Services.Acp;

/// <summary>
/// Line-oriented duplex channel to an ACP agent: one JSON-RPC message per line in each
/// direction. Separated from <see cref="AcpConnection"/> so the protocol can be exercised
/// without spawning a process.
/// </summary>
public interface IAcpTransport : IAsyncDisposable
{
    /// <summary>
    /// True while the agent is running and able to receive lines.
    /// </summary>
    bool IsAlive { get; }

    /// <summary>
    /// Starts the agent. Must be called exactly once. <paramref name="onLineAsync"/> receives
    /// every line the agent writes, in order; <paramref name="onClosed"/> runs once when the
    /// agent is gone, however that happened.
    /// </summary>
    void Start(Func<string, CancellationToken, Task> onLineAsync, Action onClosed);

    Task SendLineAsync(string line, CancellationToken cancellationToken);
}
