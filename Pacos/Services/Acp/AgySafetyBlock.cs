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
    private const char LineBreak = '\n';

    // The sign as agy is known to write it, and its emoji form: next to a marker, either will do.
    private static readonly string[] WarningSigns = [AgyErrorNotice.WarningSign, "⚠\uFE0F "];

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
    /// agy's notice apart is the warning sign that opens its line, and that nothing follows the
    /// line but the one about the retries.
    /// </summary>
    private static bool EndsWithBlockNotice(string message)
    {
        var lastLine = message
            .Split(LineBreak)
            .LastOrDefault(static line => !string.IsNullOrWhiteSpace(line)
                && !line.StartsWith(RetryTrailer, StringComparison.OrdinalIgnoreCase));

        return lastLine is not null
            && Array.Exists(WarningSigns, sign => lastLine.StartsWith(sign, StringComparison.Ordinal))
            && Array.Exists(Markers, marker => lastLine.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }
}
