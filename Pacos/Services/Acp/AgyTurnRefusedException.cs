namespace Pacos.Services.Acp;

/// <summary>
/// Raised when an agent turn ends on a refused permission request without a usable reply: agy
/// ended it on the refusal (see <see cref="AcpPromptResult.EndedOnRefusal"/>), the
/// continuations <see cref="AcpSessionPool"/> sends did not get a reply either, and there is
/// neither text nor an output file to deliver. Like <see cref="AgyTurnTimeoutException"/>,
/// deliberately not an <see cref="AcpException"/>: the chat retry policy takes an empty reply
/// for a passing failure and reruns the turn, which here would only get the same actions
/// refused again.
/// </summary>
public sealed class AgyTurnRefusedException : Exception
{
    public AgyTurnRefusedException(string message)
        : base(message)
    {
    }

    public AgyTurnRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
