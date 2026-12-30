namespace Pacos.Services.Acp;

/// <summary>
/// Outcome of one <c>session/prompt</c> turn: the agent text streamed during the turn and
/// whether Pacos had to cancel it at its deadline (see <see cref="AgyTurnTimeouts.Turn"/>). A
/// timed-out turn may still carry partial text or have written output files, so the caller
/// decides whether anything usable was produced.
/// <para>
/// <see cref="EndedOnRefusal"/> marks a turn agy ended on a permission request Pacos refused.
/// agy takes the refusal for the user stopping the agent and ends the turn there and then, so
/// the agent has said nothing since - neither what it was refused nor the rest of its reply.
/// </para>
/// <para>
/// <see cref="ContextPoisoned"/> marks a turn the content safety filters blocked (see
/// <see cref="AgySafetyBlock"/>): the session it ran in would not get another reply.
/// </para>
/// </summary>
public sealed record AcpPromptResult(string Text, bool TimedOut, bool EndedOnRefusal = false, bool ContextPoisoned = false)
{
    private const string PartSeparator = "\n\n";

    /// <summary>
    /// This turn and the prompt that took it up again as one reply: the text of both, and
    /// how the later one ended. A later prompt that said nothing leaves the turn where it
    /// was: if it had ended on a refusal, the agent has still said nothing since.
    /// </summary>
    public AcpPromptResult FollowedBy(AcpPromptResult next)
    {
        if (string.IsNullOrWhiteSpace(next.Text))
        {
            return next with { Text = Text, EndedOnRefusal = EndedOnRefusal || next.EndedOnRefusal };
        }

        return string.IsNullOrWhiteSpace(Text)
            ? next
            : next with { Text = Text.TrimEnd() + PartSeparator + next.Text.TrimStart() };
    }
}
