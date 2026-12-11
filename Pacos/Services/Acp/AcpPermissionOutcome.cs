using System.Text.Json.Serialization;

namespace Pacos.Services.Acp;

/// <summary>
/// The <c>outcome</c> member of a <c>session/request_permission</c> response: either
/// <c>selected</c> with the chosen option, or <c>cancelled</c> without one.
/// </summary>
public sealed record AcpPermissionOutcome(
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("optionId")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? OptionId);
