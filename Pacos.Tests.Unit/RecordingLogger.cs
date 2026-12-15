using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Pacos.Tests.Unit;

/// <summary>
/// Keeps the messages logged to it, formatted, for tests of what the log has to say.
/// </summary>
internal sealed class RecordingLogger : ILogger
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<string> MessagesAt(LogLevel level)
    {
        return [.. _entries.Where(entry => entry.Level == level).Select(static entry => entry.Message)];
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return null;
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        _entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
