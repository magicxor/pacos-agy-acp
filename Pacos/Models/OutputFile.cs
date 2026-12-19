namespace Pacos.Models;

/// <summary>
/// A file produced by the agent during a turn, materialised in memory so it can
/// be delivered to the user after the output directory is emptied.
/// </summary>
public sealed record OutputFile(string FileName, byte[] Content);
