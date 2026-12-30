namespace Pacos.Services.Acp;

/// <summary>
/// Recognizes a turn the content safety filters of the model backend blocked. The filters judge
/// the whole conversation, so once something in it has tripped them every later prompt of the
/// session is blocked too, and only a new session gets a reply. agy reports the block the way it
/// reports any failed turn (see <see cref="AgyErrorNotice"/>), except that a line about its own
/// retries may follow the error:
/// <c>"⚠ agent executor error: ... blocked by content safety filters: ...\nOutput retries exhausted after 4 attempts"</c>.
/// </summary>
public static class AgySafetyBlock
{
    private const string RetryTrailer = "Output retries exhausted";
    private const string BlankLine = "\n\n";
    private const char LineBreak = '\n';

    // Independent fragments of one error: any of them is enough, so a reworded part of it
    // does not hide the block.
    private static readonly string[] Markers =
    [
        "blocked by content safety filters",
        "prompt contains sensitive words",
        "Generative AI Prohibited Use policy",
        "policies.google.com/terms/generative-ai/use-policy",
    ];

    /// <summary>
    /// True when one of the turn's messages is, or ends with, a notice of a safety block.
    /// </summary>
    public static bool IsReportedIn(IEnumerable<string> messages) => messages.Any(EndsWithBlockNotice);

    /// <summary>
    /// The markers alone would also match a reply that explains or quotes the error. What sets
    /// agy's notice apart is the warning sign that opens its line, with nothing but the rest of
    /// the notice after it.
    /// </summary>
    private static bool EndsWithBlockNotice(string message)
    {
        var text = LineBreak + WithoutRetryTrailer(message);
        var noticeStart = text.LastIndexOf(AgyErrorNotice.Prefix, StringComparison.Ordinal);
        if (noticeStart < 0)
        {
            return false;
        }

        var notice = text[noticeStart..];

        return !notice.Contains(BlankLine, StringComparison.Ordinal)
            && Array.Exists(Markers, marker => notice.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Leaves agy's line about its retries out of the check: a blank line in front of it does
    /// not end the notice.
    /// </summary>
    private static string WithoutRetryTrailer(string message)
    {
        var lines = message
            .Split(LineBreak)
            .Where(static line => !line.StartsWith(RetryTrailer, StringComparison.OrdinalIgnoreCase));

        return string.Join(LineBreak, lines).Trim();
    }
}
