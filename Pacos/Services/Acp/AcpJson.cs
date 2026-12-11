using System.Text.Json;

namespace Pacos.Services.Acp;

internal static class AcpJson
{
    /// <summary>
    /// Returns the string member <paramref name="name"/> of a JSON object, or null when the
    /// element is not an object or the member is missing or not a string.
    /// </summary>
    public static string? GetStringOrNull(this JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>
    /// Returns the object or array member <paramref name="name"/> of a JSON object, or null
    /// when it is missing or of another kind.
    /// </summary>
    public static JsonElement? GetMemberOrNull(this JsonElement element, string name, JsonValueKind kind)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(name, out var value)
               && value.ValueKind == kind
            ? value
            : null;
    }
}
