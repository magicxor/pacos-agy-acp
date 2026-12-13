using System.Text.Json;

namespace Pacos.Tests.Unit;

/// <summary>
/// Builds the JSON-RPC lines agy would send, for scripting a <see cref="ScriptedAcpTransport"/>.
/// </summary>
internal static class AcpWire
{
    public const string SessionId = "11111111-2222-3333-4444-555555555555";

    public static string? MethodOf(JsonElement message)
    {
        return message.TryGetProperty("method", out var method) ? method.GetString() : null;
    }

    public static string Result(JsonElement request, string resultJson = "{}")
    {
        return Envelope($"\"id\":{IdOf(request)},\"result\":{resultJson}");
    }

    public static string Error(JsonElement request, int code, string message)
    {
        return Envelope($"\"id\":{IdOf(request)},\"error\":{JsonSerializer.Serialize(new { code, message })}");
    }

    public static string Update(string updateJson)
    {
        return Envelope($"\"method\":\"session/update\",\"params\":{{\"sessionId\":\"{SessionId}\",\"update\":{updateJson}}}");
    }

    private static string IdOf(JsonElement request) => request.GetProperty("id").GetRawText();

    private static string Envelope(string members) => "{\"jsonrpc\":\"2.0\"," + members + "}";

    public static string MessageChunk(string text, string messageId = "step-1") => Chunk("agent_message_chunk", text, messageId);

    public static string ThoughtChunk(string text) => Chunk("agent_thought_chunk", text, "step-1");

    private static string Chunk(string sessionUpdate, string text, string messageId)
    {
        return Update(JsonSerializer.Serialize(new { sessionUpdate, content = new { type = "text", text }, messageId }));
    }

    public static string ToolCall(string title)
    {
        return Update(JsonSerializer.Serialize(new { sessionUpdate = "tool_call", toolCallId = "call_1", status = "in_progress", title }));
    }

    public static string ToolCallUpdate(string status)
    {
        return Update(JsonSerializer.Serialize(new { sessionUpdate = "tool_call_update", toolCallId = "call_1", status }));
    }

    /// <summary>
    /// A message captured from agy, with the session id replaced and account details removed.
    /// </summary>
    public static string ReadCapture(string fileName)
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Files", "Acp", fileName);
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        // Re-serialized onto one line: the wire format is one message per line.
        return JsonSerializer.Serialize(document.RootElement);
    }
}
