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

    /// <summary>
    /// Both quota pools agy 1.5.28 reports: the account's own, and the one of third-party models.
    /// </summary>
    [TestCase(CapturedQuotaNotice)]
    [TestCase("\n⚠ Third-party quota reached. Please switch to Gemini models or upgrade your subscription to increase your limits. Resets in 148h3m25s.\n")]
    public void TryExtract_YieldsAMessageRecognizedAsAQuotaError(string notice)
    {
        var error = AgyErrorNotice.TryExtract([notice]);

        Assert.That(new AcpException($"agy turn failed: {error}").IsQuotaError, Is.True);
    }

    [Test]
    public void TryExtract_JoinsSeveralNotices_AndSkipsBlankMessages()
    {
        var error = AgyErrorNotice.TryExtract(["  \n", "\n⚠ model unreachable\n", "\n\n", "\n⚠ Individual quota reached.\n"]);

        Assert.That(error, Is.EqualTo("model unreachable Individual quota reached."));
    }

    /// <summary>
    /// A model may open its own reply with a warning sign. Only agy's notice has the shape of
    /// the captured one: a single line with a line break on either side.
    /// </summary>
    [TestCase("⚠ Не запускайте эту команду: она удалит данные.")]
    [TestCase("⚠ Не запускайте эту команду: она удалит данные.\n")]
    [TestCase("\n⚠ Не запускайте эту команду: она удалит данные.")]
    [TestCase("\n⚠ Осторожно.\nЭта команда удалит данные.\n")]
    [TestCase("⚠\uFE0F Внимание: сервер перезагружается.")]
    [TestCase("\n⚠\n")]
    [TestCase("\n⚠ \n")]
    public void TryExtract_ReturnsNull_ForAReplyThatOpensWithAWarningSign(string reply)
    {
        Assert.That(AgyErrorNotice.TryExtract([reply]), Is.Null);
    }

    [Test]
    public void TryExtract_ReturnsNull_WhenAWarningReplyFollowsANotice()
    {
        Assert.That(AgyErrorNotice.TryExtract([CapturedQuotaNotice, "⚠ Не запускайте эту команду."]), Is.Null);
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
