using System.Text.Json;

namespace Pacos.Tests.Unit;

/// <summary>
/// One tool of a <see cref="LocalMcpServer"/>: what it tells agy about itself, and what a call
/// with the given arguments returns as text. A handler that throws fails the tool call.
/// </summary>
internal sealed record LocalMcpTool(string Name, string Description, string InputSchemaJson, Func<JsonElement, string> Handler);
