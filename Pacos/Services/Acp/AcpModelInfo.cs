namespace Pacos.Services.Acp;

/// <summary>
/// A model agy offers to a session: its id (e.g. <c>gemini-4-hydrogen-high</c>) and its label
/// (e.g. <c>Gemini 4 Hydrogen (High)</c>). The session's model option accepts either.
/// </summary>
public sealed record AcpModelInfo(string ModelId, string? Name);
