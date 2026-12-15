using System.Text.Json;
using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

/// <summary>
/// The captures are the two updates agy 1.5.30 sent for a <c>move_file</c> tool that moved
/// one file and refused the next.
/// </summary>
[TestFixture]
[Parallelizable(scope: ParallelScope.All)]
internal sealed class AgyFileMoveTests
{
    [Test]
    public void FromToolCallUpdate_ReadsTheCapturedMove()
    {
        var move = Read(AcpWire.ReadCapture("move_file_completed.json"));

        Assert.That(move, Is.EqualTo(new AgyFileMove(
            Succeeded: true,
            Arguments: """{"fileName":"cat.png","sourceDirectory":"/home/agent/brain","targetDirectory":"/tmp/pacos-agy/123/output"}""",
            Answer: "Moved 'cat.png' to '/tmp/pacos-agy/123/output/cat.png'.")));
    }

    /// <summary>
    /// A move the server refuses comes back as an MCP tool error, which agy turns into a
    /// failed tool call with the error message as its output.
    /// </summary>
    [Test]
    public void FromToolCallUpdate_ReadsTheCapturedMoveTheServerRefused()
    {
        var move = Read(AcpWire.ReadCapture("move_file_failed.json"));

        Assert.That(move, Is.EqualTo(new AgyFileMove(
            Succeeded: false,
            Arguments: """{"fileName":"missing.png","sourceDirectory":"/home/agent/brain","targetDirectory":"/tmp/pacos-agy/123/output"}""",
            Answer: "An error occurred invoking 'move_file': Source file '/home/agent/brain/missing.png' does not exist.")));
    }

    [TestCase("""{"sessionUpdate":"tool_call_update","status":"in_progress","rawInput":{"Arguments":{"fileName":"cat.png"},"ServerName":"filemcp","ToolName":"move_file"}}""")]
    [TestCase("""{"sessionUpdate":"tool_call_update","status":"completed","rawInput":{"Arguments":{"outputDirectory":"/tmp/pacos-agy/123/output"},"ServerName":"quickchart","ToolName":"create_chart"},"rawOutput":"Saved."}""")]
    [TestCase("""{"sessionUpdate":"tool_call_update","status":"completed","rawInput":{"Prompt":"Generate an image.","TypeName":"image-generator"}}""")]
    [TestCase("""{"sessionUpdate":"tool_call_update","status":"failed","title":"File win.ini"}""")]
    public void FromToolCallUpdate_ReturnsNull_ForAnythingButAFinishedMove(string updateJson)
    {
        Assert.That(Read(AcpWire.Update(updateJson)), Is.Null);
    }

    private static AgyFileMove? Read(string message)
    {
        using var document = JsonDocument.Parse(message);

        return AgyFileMove.FromToolCallUpdate(document.RootElement.GetProperty("params").GetProperty("update"));
    }
}
