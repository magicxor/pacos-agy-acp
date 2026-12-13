using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AcpPromptResultTests
{
    /// <summary>
    /// agy opens a later message of a turn with a blank line of its own; the join must not
    /// stack another one on top.
    /// </summary>
    [Test]
    public void FollowedBy_JoinsBothTextsAsParagraphs()
    {
        var first = new AcpPromptResult("Сейчас посмотрю.\n", TimedOut: false, EndedOnRefusal: true);

        var whole = first.FollowedBy(new AcpPromptResult("\n\nНе вышло.", TimedOut: false));

        Assert.That(whole, Is.EqualTo(new AcpPromptResult("Сейчас посмотрю.\n\nНе вышло.", TimedOut: false)));
    }

    [TestCase("", "Не вышло.", "Не вышло.")]
    [TestCase("Сейчас посмотрю.", "", "Сейчас посмотрю.")]
    [TestCase("", "", "")]
    public void FollowedBy_KeepsTheOnlyTextThereIs(string firstText, string nextText, string expected)
    {
        var first = new AcpPromptResult(firstText, TimedOut: false, EndedOnRefusal: true);

        var whole = first.FollowedBy(new AcpPromptResult(nextText, TimedOut: false));

        Assert.That(whole.Text, Is.EqualTo(expected));
    }

    /// <summary>
    /// A continuation the agent answered with nothing has not got the turn past the refusal:
    /// taken for a turn that ended normally, its empty reply would be rerun from the start.
    /// </summary>
    [TestCase("")]
    [TestCase("Сейчас посмотрю.")]
    public void FollowedBy_StillEndsOnTheRefusal_WhenTheLaterPromptSaidNothing(string firstText)
    {
        var first = new AcpPromptResult(firstText, TimedOut: false, EndedOnRefusal: true);

        var whole = first.FollowedBy(new AcpPromptResult(" \n", TimedOut: false));

        Assert.That(whole, Is.EqualTo(new AcpPromptResult(firstText, TimedOut: false, EndedOnRefusal: true)));
    }

    /// <summary>
    /// How the reply ended is how its last prompt ended: normally, cut off at the deadline, or
    /// on another refusal.
    /// </summary>
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void FollowedBy_EndsTheWayTheLaterPromptEnded(bool timedOut, bool endedOnRefusal)
    {
        var first = new AcpPromptResult("Сейчас посмотрю.", TimedOut: false, EndedOnRefusal: true);

        var whole = first.FollowedBy(new AcpPromptResult("Не вышло.", timedOut, endedOnRefusal));

        Assert.Multiple(() =>
        {
            Assert.That(whole.TimedOut, Is.EqualTo(timedOut));
            Assert.That(whole.EndedOnRefusal, Is.EqualTo(endedOnRefusal));
        });
    }
}
