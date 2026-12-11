using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgyErrorNoticeTests
{
    // The agent message agy 1.5.28 sent for a turn that failed on an exhausted quota.
    private const string CapturedQuotaNotice =
        "\n⚠ Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 40h47m29s.\n";

    [Test]
    public void TryExtract_ReturnsTheErrorText_ForTheCapturedQuotaNotice()
    {
        var error = AgyErrorNotice.TryExtract([CapturedQuotaNotice]);

        Assert.That(
            error,
            Is.EqualTo("Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 40h47m29s."));
    }

    [Test]
    public void TryExtract_YieldsAMessageRecognizedAsAQuotaError()
    {
        var error = AgyErrorNotice.TryExtract([CapturedQuotaNotice]);

        Assert.That(new AcpException($"agy turn failed: {error}").IsQuotaError, Is.True);
    }

    [Test]
    public void TryExtract_JoinsSeveralNotices_AndSkipsBlankMessages()
    {
        var error = AgyErrorNotice.TryExtract(["  \n", "⚠ model unreachable", "\n\n", "⚠️ Individual quota reached."]);

        Assert.That(error, Is.EqualTo("model unreachable Individual quota reached."));
    }

    [Test]
    public void TryExtract_ReturnsNull_ForAnOrdinaryReply()
    {
        Assert.That(AgyErrorNotice.TryExtract(["Понедельник.", " А завтра вторник."]), Is.Null);
    }

    /// <summary>
    /// A reply cut short by an error is still a reply: delivering it beats discarding it.
    /// </summary>
    [Test]
    public void TryExtract_ReturnsNull_WhenANoticeFollowsRealContent()
    {
        Assert.That(AgyErrorNotice.TryExtract(["Половина ответа.", CapturedQuotaNotice]), Is.Null);
    }

    [Test]
    public void TryExtract_ReturnsNull_WhenAReplyMerelyMentionsTheMarker()
    {
        Assert.That(AgyErrorNotice.TryExtract(["Знак ⚠ означает предупреждение."]), Is.Null);
    }

    [TestCase]
    [TestCase("")]
    [TestCase(" ", "\n")]
    public void TryExtract_ReturnsNull_ForATurnWithoutText(params string[] messages)
    {
        Assert.That(AgyErrorNotice.TryExtract(messages), Is.Null);
    }
}
