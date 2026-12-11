namespace Pacos.Services.Acp;

/// <summary>
/// Raised when agy does not offer the configured chat model (or fallback model) to the session.
/// Deliberately not an <see cref="AcpException"/>: the chat retry policy retries those, and a
/// wrong model name fails identically on every attempt, each of which would spawn agy again.
/// A new session otherwise runs on agy's own default model, so continuing silently could put
/// every chat on a model nobody chose.
/// </summary>
public sealed class AgyModelNotAvailableException : Exception
{
    public AgyModelNotAvailableException(string message)
        : base(message)
    {
    }

    public AgyModelNotAvailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
