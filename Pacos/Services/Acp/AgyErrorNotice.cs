namespace Pacos.Services.Acp;

/// <summary>
/// Recognizes a turn that agy failed without saying so in the protocol. When the model backend
/// rejects a request (quota, model unreachable, ...) <c>session/prompt</c> still completes with
/// <c>stopReason: "end_turn"</c>, and the error reaches the client only as an ordinary agent
/// message of the form <c>"\n⚠ Individual quota reached. ... Resets in 40h47m29s.\n"</c>
/// (captured from agy 1.5.28). Taken at face value that text would be sent to the chat as the
/// reply and the fallback model would never be tried.
/// </summary>
public static class AgyErrorNotice
{
    internal const string WarningSign = "⚠ ";

    // A notice as agy writes it: a warning sign and one line of text, on a line of its own.
    // The line breaks around it are what tells it from a reply the model itself opened with
    // a warning sign, which must be delivered like any other.
    private const string Prefix = "\n" + WarningSign;
    private const char LineBreak = '\n';

    /// <summary>
    /// Returns the error text when the turn's text consists of error notices only, or null for
    /// a turn that said anything else. A notice that follows real content is deliberately
    /// not an error: the reply so far is still worth delivering.
    /// </summary>
    public static string? TryExtract(IEnumerable<string> messages)
    {
        var notices = new List<string>();

        foreach (var message in messages)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                continue;
            }

            if (ParseNotice(message) is not { } notice)
            {
                return null;
            }

            notices.Add(notice);
        }

        return notices.Count == 0
            ? null
            : string.Join(' ', notices);
    }

    /// <summary>
    /// True for a message that is exactly one notice.
    /// </summary>
    public static bool IsNotice(string message) => ParseNotice(message) is not null;

    /// <summary>
    /// Returns the text of a message that is exactly one notice, or null for any other message.
    /// </summary>
    private static string? ParseNotice(string message)
    {
        if (!message.StartsWith(Prefix, StringComparison.Ordinal) || message[^1] != LineBreak)
        {
            return null;
        }

        var text = message[Prefix.Length..^1];

        return string.IsNullOrWhiteSpace(text) || text.Contains(LineBreak, StringComparison.Ordinal)
            ? null
            : text.Trim();
    }
}
