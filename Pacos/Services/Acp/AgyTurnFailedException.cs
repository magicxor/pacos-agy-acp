namespace Pacos.Services.Acp;

/// <summary>
/// Raised when agy ended a turn with nothing but an error notice (see <see cref="AgyErrorNotice"/>):
/// the model backend rejected a request, e.g. on an exhausted quota. Unlike the other
/// <see cref="AcpException"/>s it says nothing against the connection, which is in order, and the
/// turn may well have done work before it failed — files it wrote are still there.
/// </summary>
public sealed class AgyTurnFailedException : AcpException
{
    public AgyTurnFailedException(string message)
        : base(message)
    {
    }

    public AgyTurnFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
