namespace Pacos.Services.Acp;

/// <summary>
/// The two nested deadlines of one agent turn, derived from a single budget so they can never
/// be configured out of order:
/// <list type="number">
/// <item><see cref="Turn"/> — when it passes, Pacos sends <c>session/cancel</c>. agy then ends
/// the turn itself and whatever it produced so far is still delivered, flagged as timed out.</item>
/// <item><see cref="Watchdog"/> — when agy has not ended the turn by then either, it is taken
/// for hung and its process is killed. The distance to <see cref="Turn"/> is
/// <see cref="CancelGrace"/>: agy has to stop running tools and subagents and flush the reply,
/// which a proportional margin alone would not cover on a short budget.</item>
/// </list>
/// </summary>
public sealed record AgyTurnTimeouts(TimeSpan Turn, TimeSpan Watchdog)
{
    private const double CancelGraceFraction = 0.15;

    /// <summary>
    /// The least time agy gets to end a cancelled turn, however short the budget.
    /// </summary>
    public static readonly TimeSpan MinimumCancelGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long agy may take to end the turn after <c>session/cancel</c>.
    /// </summary>
    public TimeSpan CancelGrace => Watchdog - Turn;

    /// <summary>
    /// The deadlines for what is left of the budget once <paramref name="elapsed"/> of it is
    /// spent, for a turn that takes more than one prompt; <c>null</c> when nothing is left.
    /// </summary>
    public AgyTurnTimeouts? After(TimeSpan elapsed)
    {
        var remaining = Turn - elapsed;

        return remaining > TimeSpan.Zero
            ? new AgyTurnTimeouts(remaining, remaining + CancelGrace)
            : null;
    }

    public static AgyTurnTimeouts FromBudget(int turnSeconds)
    {
        var graceSeconds = Math.Max(
            (int)Math.Ceiling(turnSeconds * CancelGraceFraction),
            (int)MinimumCancelGrace.TotalSeconds);

        return new AgyTurnTimeouts(
            TimeSpan.FromSeconds(turnSeconds),
            TimeSpan.FromSeconds(turnSeconds + graceSeconds));
    }
}
