using System.Text.Json;

namespace Pacos.Services.Acp;

/// <summary>
/// What <c>session/new</c> reports about a freshly created session.
/// </summary>
/// <param name="SessionId">The id every later request for the session carries.</param>
/// <param name="CurrentModeId">The mode the session starts in.</param>
/// <param name="ModelOptionId">
/// The id of the configuration option that selects the model, or null when the session
/// offers none.
/// </param>
/// <param name="AvailableModels">The models the session can run on, for error messages.</param>
public sealed record AcpSessionInfo(
    string SessionId,
    string? CurrentModeId,
    string? ModelOptionId,
    IReadOnlyList<AcpModelInfo> AvailableModels)
{
    private const string ModelCategory = "model";

    public static AcpSessionInfo Parse(JsonElement result)
    {
        if (result.GetStringOrNull("sessionId") is not { Length: > 0 } sessionId)
        {
            throw new AcpException("session/new did not return a sessionId");
        }

        var currentModeId = result.GetMemberOrNull("modes", JsonValueKind.Object)?.GetStringOrNull("currentModeId");
        var modelOption = FindModelOption(result);

        // agy also lists every model with its thinking level under "models" - exactly the ids and
        // labels `agy models` prints. That member is not part of ACP, so it is only preferred
        // while it is there; the model option of the protocol proper lists the families.
        var models = ReadModels(
            result.GetMemberOrNull("models", JsonValueKind.Object)?.GetMemberOrNull("availableModels", JsonValueKind.Array),
            idName: "modelId");
        if (models.Count == 0)
        {
            models = ReadModels(modelOption?.GetMemberOrNull("options", JsonValueKind.Array), idName: "value");
        }

        return new AcpSessionInfo(sessionId, currentModeId, modelOption?.GetStringOrNull("id"), models);
    }

    private static JsonElement? FindModelOption(JsonElement result)
    {
        if (result.GetMemberOrNull("configOptions", JsonValueKind.Array) is not { } options)
        {
            return null;
        }

        foreach (var option in options.EnumerateArray())
        {
            if (option.GetStringOrNull("category") == ModelCategory)
            {
                return option;
            }
        }

        return null;
    }

    private static List<AcpModelInfo> ReadModels(JsonElement? elements, string idName)
    {
        var models = new List<AcpModelInfo>();
        if (elements is not { } array)
        {
            return models;
        }

        foreach (var element in array.EnumerateArray())
        {
            if (element.GetStringOrNull(idName) is { Length: > 0 } id)
            {
                models.Add(new AcpModelInfo(id, element.GetStringOrNull("name")));
            }
        }

        return models;
    }
}
