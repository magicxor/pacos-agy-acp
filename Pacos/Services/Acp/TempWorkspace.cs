using Pacos.Models;

namespace Pacos.Services.Acp;

/// <summary>
/// The scratch area of one turn underneath a chat's agy working directory. Files the
/// user attached are written into <see cref="InputDirectory"/>; files the agent
/// is asked to deliver are collected from <see cref="OutputDirectory"/> and sent to
/// the user; <see cref="TempDirectory"/> is agent scratch space (e.g. something it
/// downloaded only to read) that is never collected or sent.
/// <para>
/// The input and temp directories are the turn's own and are deleted with it on disposal.
/// The output directory is the chat's: the same path turn after turn, emptied before a turn
/// and after it. The agent has to name it in every call that delivers a file, and its
/// conversation is full of the paths of earlier turns; a file moved to the output directory
/// of another turn was lost without a word, FileMcp creating the missing directory for it.
/// A chat with one output directory has no other one to name.
/// </para>
/// </summary>
public sealed class TempWorkspace : IDisposable
{
    private const string TurnsFolderName = ".turns";
    private const string OutputFolderName = "output";

    // Every file under the output directory, hidden ones included. A directory that cannot
    // be read is passed over: an exception here would fail every turn of the chat for as
    // long as the directory stays, and its files could not be delivered anyway.
    private static readonly EnumerationOptions OutputFileSearch = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.None,
    };

    private readonly HashSet<string> _staleOutputFiles;

    private TempWorkspace(
        string turnDirectory,
        string inputDirectory,
        string outputDirectory,
        string tempDirectory,
        HashSet<string> staleOutputFiles)
    {
        TurnDirectory = turnDirectory;
        InputDirectory = inputDirectory;
        OutputDirectory = outputDirectory;
        TempDirectory = tempDirectory;
        _staleOutputFiles = staleOutputFiles;
    }

    public string TurnDirectory { get; }

    public string InputDirectory { get; }

    public string OutputDirectory { get; }

    /// <summary>
    /// Agent scratch space for files it needs during the turn but that must NOT be
    /// delivered to the user (e.g. a page it downloaded only to read). Never collected
    /// by <see cref="CollectOutputFiles"/>; removed with the rest of the turn on disposal.
    /// </summary>
    public string TempDirectory { get; }

    /// <summary>
    /// Files an earlier turn left in the output directory that could not be removed before
    /// this one. They are not this turn's output and are never collected.
    /// </summary>
    public IReadOnlyCollection<string> StaleOutputFiles => _staleOutputFiles;

    /// <summary>
    /// Sets up the directories of a new turn. The turns of a chat must not overlap: they
    /// share the output directory, which is emptied here.
    /// </summary>
    public static TempWorkspace Create(string chatWorkingDir)
    {
        var turnId = Guid.NewGuid().ToString("N");
        var turnDirectory = Path.Combine(chatWorkingDir, TurnsFolderName, turnId);
        var inputDirectory = Path.Combine(turnDirectory, "input");
        var tempDirectory = Path.Combine(turnDirectory, "temp");
        var outputDirectory = Path.Combine(chatWorkingDir, OutputFolderName);

        Directory.CreateDirectory(inputDirectory);
        Directory.CreateDirectory(tempDirectory);
        Directory.CreateDirectory(outputDirectory);

        EmptyQuietly(outputDirectory);
        var staleOutputFiles = Directory
            .EnumerateFiles(outputDirectory, "*", OutputFileSearch)
            .ToHashSet(StringComparer.Ordinal);

        return new TempWorkspace(turnDirectory, inputDirectory, outputDirectory, tempDirectory, staleOutputFiles);
    }

    /// <summary>
    /// Writes an attached file into the input directory and returns its full path.
    /// </summary>
    public string WriteInputFile(byte[] content, string fileName)
    {
        var safeName = SanitizeFileName(fileName);
        var path = Path.Combine(InputDirectory, safeName);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>
    /// True when the agent has placed at least one file in the output directory.
    /// </summary>
    public bool HasOutputFiles() => EnumerateOutputFiles().Any();

    /// <summary>
    /// Reads every file the agent placed in the output directory into memory.
    /// </summary>
    public IReadOnlyList<OutputFile> CollectOutputFiles()
    {
        var files = new List<OutputFile>();
        foreach (var path in EnumerateOutputFiles())
        {
            files.Add(new OutputFile(Path.GetFileName(path), File.ReadAllBytes(path)));
        }

        return files;
    }

    private IEnumerable<string> EnumerateOutputFiles()
    {
        return Directory.Exists(OutputDirectory)
            ? Directory
                .EnumerateFiles(OutputDirectory, "*", OutputFileSearch)
                .Where(path => !_staleOutputFiles.Contains(path))
            : [];
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return "attachment";
        }

        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name;
    }

    public void Dispose()
    {
        DeleteQuietly(TurnDirectory);
        EmptyQuietly(OutputDirectory);
    }

    /// <summary>
    /// Removes what is in the directory and leaves the directory itself, as far as it goes.
    /// </summary>
    private static void EmptyQuietly(string directory)
    {
        try
        {
            foreach (var entry in Directory.GetFileSystemEntries(directory))
            {
                DeleteQuietly(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; what stays behind is left out of the next turn's output.
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; leftover scratch files are harmless.
        }
    }
}
