using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgySubagentTurnTests
{
    // The two messages of a turn agy 1.5.30 ran with an image subagent, the reply shortened.
    private const string WaitingNote = "Рисую рыжего кота в скафандре, скоро покажу результат!";
    private const string Reply = "\n\nГотово! Вот рыжий кот в скафандре.";

    private const string QuotaNotice = "\n⚠ Individual quota reached.\n";

    [Test]
    public void IsLaunch_RecognizesTheCapturedSubagentToolCall()
    {
        using var document = JsonDocument.Parse(AcpWire.ReadCapture("subagent_tool_call.json"));

        Assert.That(AgySubagentTurn.IsLaunch(UpdateOf(document)), Is.True);
    }

    [TestCase("""{"sessionUpdate":"tool_call","toolCallId":"call_1","name":"move_file","status":"in_progress","title":"MCP Tool move_file"}""")]
    [TestCase("""{"sessionUpdate":"tool_call","toolCallId":"call_1","status":"in_progress","title":"Search the web"}""")]
    public void IsLaunch_IsFalse_ForAnotherToolCall(string toolCallJson)
    {
        using var document = JsonDocument.Parse(AcpWire.Update(toolCallJson));

        Assert.That(AgySubagentTurn.IsLaunch(UpdateOf(document)), Is.False);
    }

    [Test]
    public void ReplyOf_LeavesOutEveryMessageBeforeTheLastOne()
    {
        var reply = AgySubagentTurn.ReplyOf([WaitingNote, "Картинка почти готова.", Reply]);

        Assert.That(reply, Is.EqualTo(new[] { Reply }));
    }

    [Test]
    public void ReplyOf_KeepsTheOnlyMessageThereIs()
    {
        var reply = AgySubagentTurn.ReplyOf([WaitingNote]);

        Assert.That(reply, Is.EqualTo(new[] { WaitingNote }));
    }

    [Test]
    public void ReplyOf_ReturnsNothing_ForATurnWithoutText()
    {
        Assert.That(AgySubagentTurn.ReplyOf([]), Is.Empty);
    }

    /// <summary>
    /// The notice agy ends a failed turn with comes last, but it is not what the agent had to
    /// say: taken for the reply, it would replace the one the error cut short.
    /// </summary>
    [Test]
    public void ReplyOf_KeepsTheReplyAnErrorNoticeFollows()
    {
        var reply = AgySubagentTurn.ReplyOf([WaitingNote, Reply, QuotaNotice]);

        Assert.That(reply, Is.EqualTo(new[] { Reply, QuotaNotice }));
    }

    /// <summary>
    /// A turn that failed while the agent was still waiting has nothing but the note to show
    /// for itself, and delivering that beats delivering the bare error.
    /// </summary>
    [Test]
    public void ReplyOf_KeepsTheWaitingNote_WhenOnlyAnErrorNoticeFollowsIt()
    {
        var reply = AgySubagentTurn.ReplyOf([WaitingNote, QuotaNotice]);

        Assert.That(reply, Is.EqualTo(new[] { WaitingNote, QuotaNotice }));
    }

    [Test]
    public void ReplyOf_LooksPastABlankLastMessage()
    {
        var reply = AgySubagentTurn.ReplyOf([WaitingNote, Reply, "\n"]);

        Assert.That(reply, Is.EqualTo(new[] { Reply, "\n" }));
    }

    private static JsonElement UpdateOf(JsonDocument message) => message.RootElement.GetProperty("params").GetProperty("update");
}
