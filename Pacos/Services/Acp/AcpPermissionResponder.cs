using System.Text.Json;

namespace Pacos.Services.Acp;

/// <summary>
/// Answers agy's <c>session/request_permission</c> requests. agy asks the client about every
/// action its permission rules (see <see cref="AgySecurityPolicyHostedService"/>) neither allow
/// nor deny; nobody is there to approve anything, so each request is refused. This is what
/// keeps the policy fail-closed: the allow list is the complete set of things the agent may do.
/// agy takes a refusal for the user stopping the agent and ends the turn on it, which is why
/// <see cref="AcpSessionPool"/> then prompts the agent once more to let it finish its reply.
/// </summary>
public static class AcpPermissionResponder
{
    private const string RejectOnceKind = "reject_once";
    private const string SelectedOutcome = "selected";
    private const string CancelledOutcome = "cancelled";

    /// <summary>
    /// Refuses the request with its one-time reject option. The "always" options are never
    /// chosen, not even the rejecting one: agy persists them as rules in settings.json, which
    /// would let a single request rewrite the policy for every chat. Without a one-time reject
    /// option the request is reported as cancelled, which agy also treats as not granted.
    /// </summary>
    public static AcpPermissionOutcome Reject(JsonElement parameters)
    {
        if (parameters.GetMemberOrNull("options", JsonValueKind.Array) is { } options)
        {
            foreach (var option in options.EnumerateArray())
            {
                if (option.GetStringOrNull("kind") == RejectOnceKind
                    && option.GetStringOrNull("optionId") is { Length: > 0 } optionId)
                {
                    return new AcpPermissionOutcome(SelectedOutcome, optionId);
                }
            }
        }

        return new AcpPermissionOutcome(CancelledOutcome, OptionId: null);
    }

    /// <summary>
    /// A short description of what was asked for, for the log.
    /// </summary>
    public static string Describe(JsonElement parameters)
    {
        var toolCall = parameters.GetMemberOrNull("toolCall", JsonValueKind.Object);
        var title = toolCall?.GetStringOrNull("title");
        var kind = toolCall?.GetStringOrNull("kind");

        return (title, kind) switch
        {
            (not null, not null) => $"{title} ({kind})",
            (not null, null) => title,
            (null, not null) => kind,
            _ => "(no description)",
        };
    }
}
