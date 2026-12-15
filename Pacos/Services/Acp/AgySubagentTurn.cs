using System.Text.Json;

namespace Pacos.Services.Acp;

/// <summary>
/// Tells the reply of a turn that ran a subagent from what the agent said while waiting for
/// it. agy runs a subagent in the background: the <c>invoke_subagent</c> tool call completes
/// at once, the agent writes that it has started the subagent and is waiting, and agy wakes it
/// within the same turn once the subagent is done. Nothing in the protocol marks that note:
/// it is an agent message like the reply, with only a message id of its own (captured from
/// agy 1.5.30). What tells them apart is their order - the reply comes last.
/// </summary>
public static class AgySubagentTurn
{
    // agy's own addition to the tool call update: ACP has only a title, meant for display.
    private const string ToolNameProperty = "name";
    private const string LaunchToolName = "invoke_subagent";

    /// <summary>
    /// True for the <c>tool_call</c> update with which agy reports the launch of a subagent.
    /// </summary>
    public static bool IsLaunch(JsonElement toolCall) => toolCall.GetStringOrNull(ToolNameProperty) == LaunchToolName;

    /// <summary>
    /// Returns the messages that make up the reply of a turn that ran a subagent: the last
    /// one with content of its own, and whatever follows it. An error notice of agy has none
    /// (see <see cref="AgyErrorNotice"/>), so a reply it cut short is not taken for a note
    /// about waiting and dropped in favor of the notice.
    /// </summary>
    public static IReadOnlyList<string> ReplyOf(IReadOnlyList<string> messages)
    {
        for (var index = messages.Count - 1; index > 0; index--)
        {
            if (HasContent(messages[index]))
            {
                return [.. messages.Skip(index)];
            }
        }

        return messages;
    }

    private static bool HasContent(string message) => !string.IsNullOrWhiteSpace(message) && !AgyErrorNotice.IsNotice(message);
}
