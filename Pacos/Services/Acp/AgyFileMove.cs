using System.Text.Json;

namespace Pacos.Services.Acp;

/// <summary>
/// A finished <c>move_file</c> call, as the <c>tool_call_update</c> of agy reports it: what
/// the agent asked the file server to move, and what the server answered. Nothing else tells
/// why a file the agent says it delivered never reached the chat - a move into the wrong
/// directory succeeds like any other.
/// <para>
/// agy 1.5.30 runs every MCP tool through a tool of its own, <c>call_mcp_tool</c>: the raw
/// input names the server's tool and carries its arguments, the raw output is the text the
/// server answered with, and a tool error makes it a failed call (all captured).
/// </para>
/// </summary>
/// <param name="Succeeded">False when the server refused the move or failed at it.</param>
/// <param name="Arguments">The arguments of the call, as the JSON agy sent.</param>
/// <param name="Answer">The text the server answered with; its error message for a failed move.</param>
public sealed record AgyFileMove(bool Succeeded, string Arguments, string Answer)
{
    private const string MoveFileToolName = "move_file";
    private const string CompletedStatus = "completed";
    private const string FailedStatus = "failed";

    /// <summary>
    /// Returns the move a <c>tool_call_update</c> reports the end of, or null for any other
    /// update: another tool, or a move that is still running.
    /// </summary>
    public static AgyFileMove? FromToolCallUpdate(JsonElement update)
    {
        var status = update.GetStringOrNull("status");
        if (status is not (CompletedStatus or FailedStatus))
        {
            return null;
        }

        if (update.GetMemberOrNull("rawInput", JsonValueKind.Object) is not { } input
            || input.GetStringOrNull("ToolName") != MoveFileToolName)
        {
            return null;
        }

        return new AgyFileMove(
            Succeeded: status == CompletedStatus,
            Arguments: input.GetMemberOrNull("Arguments", JsonValueKind.Object)?.GetRawText() ?? "{}",
            Answer: update.GetStringOrNull("rawOutput") ?? string.Empty);
    }
}
