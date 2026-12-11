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
    private const char Marker = '⚠';
    private const char EmojiVariationSelector = '️';

    /// <summary>
    /// Returns the error text when the turn consists of error notices only, or null for a
    /// turn that produced anything else. A notice that follows real content is deliberately
    /// not an error: the reply so far is still worth delivering.
    /// </summary>
    public static string? TryExtract(IEnumerable<string> messages)
    {
        var notices = new List<string>();

        foreach (var message in messages)
        {
            var text = message.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (text[0] != Marker)
            {
                return null;
            }

            notices.Add(text.TrimStart(Marker, EmojiVariationSelector).Trim());
        }

        return notices.Count == 0
            ? null
            : string.Join(' ', notices);
    }
}
