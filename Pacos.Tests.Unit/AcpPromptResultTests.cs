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
    /// How the reply ended is how its last prompt ended: cut off at the deadline, or on
    /// another refusal.
    /// </summary>
    [TestCase(true, false)]
    [TestCase(false, true)]
    public void FollowedBy_EndsTheWayTheLaterPromptEnded(bool timedOut, bool endedOnRefusal)
    {
        var first = new AcpPromptResult("Сейчас посмотрю.", TimedOut: false, EndedOnRefusal: true);

        var whole = first.FollowedBy(new AcpPromptResult(string.Empty, timedOut, endedOnRefusal));

        Assert.Multiple(() =>
        {
            Assert.That(whole.TimedOut, Is.EqualTo(timedOut));
            Assert.That(whole.EndedOnRefusal, Is.EqualTo(endedOnRefusal));
        });
    }
}
