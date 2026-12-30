using Pacos.Constants;
using Pacos.Extensions;

namespace Pacos.Models;

/// <summary>
/// The agent's reply to one turn. <see cref="TimedOut"/> marks a partial reply: the turn hit
/// its time budget, and only what was produced before the deadline is delivered.
/// <see cref="ContextReset"/> marks a turn the content safety filters blocked, which cost the
/// chat its session.
/// </summary>
public sealed record ChatResponseInfo(
    string Text,
    IReadOnlyCollection<OutputFile> Files,
    bool TimedOut = false,
    bool ContextReset = false)
{
    private const string NoticeSeparator = "\n\n";

    // A reset outweighs a timeout, whose notice offers to continue a conversation that is gone.
    private string? Notice => this switch
    {
        { ContextReset: true } => Const.ContextResetNotice,
        { TimedOut: true } => Const.TurnTimeoutNotice,
        _ => null,
    };

    /// <summary>
    /// The text to send, cut to <paramref name="maxLength"/>. A partial reply ends with
    /// <see cref="Const.TurnTimeoutNotice"/>, a blocked one with
    /// <see cref="Const.ContextResetNotice"/>; the text is cut before the notice is appended,
    /// so a long reply never loses it.
    /// </summary>
    public string ToReplyText(int maxLength)
    {
        if (Notice is not { } notice)
        {
            return Text.Cut(maxLength);
        }

        if (string.IsNullOrWhiteSpace(Text))
        {
            return notice.Cut(maxLength);
        }

        var textLength = maxLength - NoticeSeparator.Length - notice.Length;
        return textLength <= 0
            ? notice.Cut(maxLength)
            : Text.Cut(textLength) + NoticeSeparator + notice;
    }
}
