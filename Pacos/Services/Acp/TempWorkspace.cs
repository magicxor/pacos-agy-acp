using Pacos.Models;

namespace Pacos.Services.Acp;

/// <summary>
/// The scratch area of one turn underneath a chat's agy working directory. Files the
/// user attached are written into <see cref="InputDirectory"/>; files the agent
/// is asked to deliver are collected from <see cref="OutputDirectory"/> and sent to
/// the user; <see cref="TempDirectory"/> is agent scratch space (e.g. something it
/// downloaded only to read) that is never collected or sent.
/// <para>
/// All three directories are the chat's: the same path turn after turn, emptied before a turn
/// and after it. The agent names them in its tool calls, and its conversation is full of the
/// paths of earlier turns; a path that changed from turn to turn was mistyped or taken from an
/// earlier turn, and the file was lost or not found - FileMcp even created the missing
/// directory for a move. A chat with one directory of each kind has no other one to name, and
/// its paths carry no random part to copy wrong.
/// </para>
/// </summary>
public sealed class TempWorkspace : IDisposable
{
    private const string InputFolderName = "input";
    private const string OutputFolderName = "output";
    private const string TempFolderName = "temp";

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
        string inputDirectory,
        string outputDirectory,
        string tempDirectory,
        HashSet<string> staleOutputFiles)
    {
        InputDirectory = inputDirectory;
        OutputDirectory = outputDirectory;
        TempDirectory = tempDirectory;
        _staleOutputFiles = staleOutputFiles;
    }

    public string InputDirectory { get; }

    public string OutputDirectory { get; }

    /// <summary>
    /// Agent scratch space for files it needs during the turn but that must NOT be
    /// delivered to the user (e.g. a page it downloaded only to read). Never collected
    /// by <see cref="CollectOutputFiles"/>; emptied before a turn and after it.
    /// </summary>
    public string TempDirectory { get; }

    /// <summary>
    /// Files an earlier turn left in the output directory that could not be removed before
    /// this one. They are not this turn's output and are never collected.
    /// </summary>
    public IReadOnlyCollection<string> StaleOutputFiles => _staleOutputFiles;

    /// <summary>
    /// Sets up the directories of a new turn. The turns of a chat must not overlap: they
    /// share the directories, which are emptied here.
    /// </summary>
    public static TempWorkspace Create(string chatWorkingDir)
    {
        var inputDirectory = PrepareEmptyDirectory(chatWorkingDir, InputFolderName);
        var tempDirectory = PrepareEmptyDirectory(chatWorkingDir, TempFolderName);
        var outputDirectory = PrepareEmptyDirectory(chatWorkingDir, OutputFolderName);

        var staleOutputFiles = Directory
            .EnumerateFiles(outputDirectory, "*", OutputFileSearch)
            .ToHashSet(StringComparer.Ordinal);

        return new TempWorkspace(inputDirectory, outputDirectory, tempDirectory, staleOutputFiles);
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
        EmptyQuietly(InputDirectory);
        EmptyQuietly(TempDirectory);
        EmptyQuietly(OutputDirectory);
    }

    private static string PrepareEmptyDirectory(string chatWorkingDir, string folderName)
    {
        var directory = Path.Combine(chatWorkingDir, folderName);
        Directory.CreateDirectory(directory);
        EmptyQuietly(directory);
        return directory;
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
            // Best-effort cleanup; what stays behind in the output directory is left out of the
            // next turn's output, and leftover input or scratch files are harmless.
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
