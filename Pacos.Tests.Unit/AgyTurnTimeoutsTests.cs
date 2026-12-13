using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgyTurnTimeoutsTests
{
    [Test]
    public void FromBudget_DefaultBudget_ProducesExpectedTiers()
    {
        var timeouts = AgyTurnTimeouts.FromBudget(300);

        Assert.Multiple(() =>
        {
            Assert.That(timeouts.Turn, Is.EqualTo(TimeSpan.FromSeconds(300)));
            Assert.That(timeouts.Watchdog, Is.EqualTo(TimeSpan.FromSeconds(345)));
            Assert.That(timeouts.CancelGrace, Is.EqualTo(TimeSpan.FromSeconds(45)));
        });
    }

    /// <summary>
    /// After <c>session/cancel</c> agy still has to stop its tools and subagents and deliver the
    /// reply, so even the shortest budget must leave the full minimum grace before the
    /// watchdog gives up on it.
    /// </summary>
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(60)]
    [TestCase(300)]
    [TestCase(3600)]
    public void FromBudget_AlwaysLeavesTheMinimumCancelGraceAfterTheTurn(int turnSeconds)
    {
        var timeouts = AgyTurnTimeouts.FromBudget(turnSeconds);

        Assert.Multiple(() =>
        {
            Assert.That(timeouts.Turn, Is.EqualTo(TimeSpan.FromSeconds(turnSeconds)));
            Assert.That(timeouts.CancelGrace, Is.GreaterThanOrEqualTo(AgyTurnTimeouts.MinimumCancelGrace));
            Assert.That(timeouts.Watchdog, Is.EqualTo(timeouts.Turn + timeouts.CancelGrace));
        });
    }

    [Test]
    public void FromBudget_ShortBudget_WatchdogCoversTheMinimumCancelGrace()
    {
        Assert.That(AgyTurnTimeouts.FromBudget(1).Watchdog, Is.EqualTo(TimeSpan.FromSeconds(11)));
    }

    [Test]
    public void After_LeavesTheRestOfTheBudget_WithTheSameCancelGrace()
    {
        var rest = AgyTurnTimeouts.FromBudget(300).After(TimeSpan.FromSeconds(100));

        Assert.That(rest, Is.EqualTo(new AgyTurnTimeouts(TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(245))));
    }

    [TestCase(300)]
    [TestCase(301)]
    public void After_LeavesNothing_OnceTheBudgetIsSpent(int elapsedSeconds)
    {
        Assert.That(AgyTurnTimeouts.FromBudget(300).After(TimeSpan.FromSeconds(elapsedSeconds)), Is.Null);
    }

    [Test]
    public void FromBudget_LongBudget_CancelGraceGrowsWithTheBudget()
    {
        Assert.That(AgyTurnTimeouts.FromBudget(3600).CancelGrace, Is.EqualTo(TimeSpan.FromSeconds(540)));
    }
}
