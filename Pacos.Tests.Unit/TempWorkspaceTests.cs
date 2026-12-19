using Pacos.Services.Acp;

namespace Pacos.Tests.Unit;

[TestFixture]
internal sealed class TempWorkspaceTests
{
    [Test]
    public void HasOutputFiles_IsTrueOnlyOnceTheOutputDirectoryHoldsAFile()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chatWorkingDir);

        try
        {
            using var workspace = TempWorkspace.Create(chatWorkingDir);

            var whenEmpty = workspace.HasOutputFiles();
            File.WriteAllText(Path.Combine(workspace.TempDirectory, "scratch.bin"), "do not deliver");
            File.WriteAllText(Path.Combine(workspace.InputDirectory, "attached.txt"), "from the user");
            var withOnlyInputAndScratch = workspace.HasOutputFiles();
            Directory.CreateDirectory(Path.Combine(workspace.OutputDirectory, "nested"));
            var withAnEmptySubdirectory = workspace.HasOutputFiles();
            File.WriteAllText(Path.Combine(workspace.OutputDirectory, "nested", "delivered.txt"), "deliver me");

            using (Assert.EnterMultipleScope())
            {
                Assert.That(whenEmpty, Is.False);
                Assert.That(withOnlyInputAndScratch, Is.False);
                Assert.That(withAnEmptySubdirectory, Is.False);
                Assert.That(workspace.HasOutputFiles(), Is.True);
            }
        }
        finally
        {
            if (Directory.Exists(chatWorkingDir))
            {
                Directory.Delete(chatWorkingDir, recursive: true);
            }
        }
    }

    /// <summary>
    /// The agent names these directories in its tool calls. A path that changed from turn to
    /// turn could be mistyped or taken from an earlier turn of the conversation, and the file
    /// would be lost or not found; one path per chat cannot be mixed up.
    /// </summary>
    [Test]
    public void Directories_AreTheSameForEveryTurnOfAChat()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));

        try
        {
            string[] firstDirectories;
            using (var first = TempWorkspace.Create(chatWorkingDir))
            {
                firstDirectories = [first.InputDirectory, first.TempDirectory, first.OutputDirectory];
            }

            using var second = TempWorkspace.Create(chatWorkingDir);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(
                    firstDirectories,
                    Is.EqualTo(new[]
                    {
                        Path.Combine(chatWorkingDir, "input"),
                        Path.Combine(chatWorkingDir, "temp"),
                        Path.Combine(chatWorkingDir, "output"),
                    }));
                Assert.That(
                    new[] { second.InputDirectory, second.TempDirectory, second.OutputDirectory },
                    Is.EqualTo(firstDirectories));
            }
        }
        finally
        {
            if (Directory.Exists(chatWorkingDir))
            {
                Directory.Delete(chatWorkingDir, recursive: true);
            }
        }
    }

    /// <summary>
    /// Something may still be writing when a turn ends - a download the turn was cancelled in
    /// the middle of. What arrives after the turn must not go out with the next one, nor be
    /// taken by the next turn for a file of its own.
    /// </summary>
    [TestCase("input")]
    [TestCase("temp")]
    [TestCase("output")]
    public void Create_EmptiesADirectoryOfWhatWasLeftThere(string folderName)
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(chatWorkingDir, folderName);
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        File.WriteAllText(Path.Combine(directory, "late.png"), "arrived after its turn");
        File.WriteAllText(Path.Combine(directory, "nested", "late.txt"), "arrived after its turn");

        try
        {
            using var workspace = TempWorkspace.Create(chatWorkingDir);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Directory.GetFileSystemEntries(directory), Is.Empty);
                Assert.That(workspace.HasOutputFiles(), Is.False);
                Assert.That(workspace.CollectOutputFiles(), Is.Empty);
                Assert.That(workspace.StaleOutputFiles, Is.Empty);
            }
        }
        finally
        {
            if (Directory.Exists(chatWorkingDir))
            {
                Directory.Delete(chatWorkingDir, recursive: true);
            }
        }
    }

    [Test]
    public void Dispose_EmptiesEveryDirectoryAndKeepsIt()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));

        try
        {
            string[] directories;
            using (var workspace = TempWorkspace.Create(chatWorkingDir))
            {
                directories = [workspace.InputDirectory, workspace.TempDirectory, workspace.OutputDirectory];
                foreach (var directory in directories)
                {
                    Directory.CreateDirectory(Path.Combine(directory, "nested"));
                    File.WriteAllText(Path.Combine(directory, "file.txt"), "from the turn");
                    File.WriteAllText(Path.Combine(directory, "nested", "file.txt"), "from the turn");
                }
            }

            using (Assert.EnterMultipleScope())
            {
                foreach (var directory in directories)
                {
                    Assert.That(Directory.Exists(directory), Is.True, directory);
                    Assert.That(Directory.GetFileSystemEntries(directory), Is.Empty, directory);
                }
            }
        }
        finally
        {
            if (Directory.Exists(chatWorkingDir))
            {
                Directory.Delete(chatWorkingDir, recursive: true);
            }
        }
    }

    /// <summary>
    /// A file the cleanup could not remove would otherwise go out again with every reply of
    /// the chat. Whether a file can be made impossible to remove depends on the system and on
    /// the account; where it cannot, the test is inconclusive.
    /// </summary>
    [Test]
    public void CollectOutputFiles_LeavesOutAFileThatCouldNotBeRemovedBeforeTheTurn()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        var pinnedDirectory = Directory.CreateDirectory(Path.Combine(chatWorkingDir, "output", "pinned")).FullName;
        var stalePath = Path.Combine(pinnedDirectory, "stale.txt");
        File.WriteAllText(stalePath, "from an earlier turn");
        FileStream? openHandle = null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                openHandle = new FileStream(stalePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            else
            {
                File.SetUnixFileMode(pinnedDirectory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            using var workspace = TempWorkspace.Create(chatWorkingDir);
            Assume.That(File.Exists(stalePath), Is.True, "the file could be removed all the same");

            var beforeTheAgentWroteAnything = workspace.HasOutputFiles();
            File.WriteAllText(Path.Combine(workspace.OutputDirectory, "fresh.txt"), "from this turn");
            var collectedNames = workspace.CollectOutputFiles().Select(file => file.FileName).ToList();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(workspace.StaleOutputFiles, Is.EqualTo(new[] { stalePath }));
                Assert.That(beforeTheAgentWroteAnything, Is.False);
                Assert.That(collectedNames, Has.Count.EqualTo(1));
                Assert.That(collectedNames, Has.Member("fresh.txt"));
            }
        }
        finally
        {
            openHandle?.Dispose();

            // An account that removed the directory all the same has left nothing to restore.
            if (!OperatingSystem.IsWindows() && Directory.Exists(pinnedDirectory))
            {
                File.SetUnixFileMode(pinnedDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Directory.Delete(chatWorkingDir, recursive: true);
        }
    }

    /// <summary>
    /// The output directory outlives the turn, and so does what cannot be removed from it. A
    /// leftover directory that cannot even be read must not fail the turn - it would fail
    /// every later turn of the chat as well.
    /// </summary>
    [Test]
    public void Create_PassesOverALeftoverDirectoryThatCannotBeRead()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Takes the permission to read a directory away with a Unix file mode.");
            return;
        }

        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        var lockedDirectory = Directory.CreateDirectory(Path.Combine(chatWorkingDir, "output", "locked")).FullName;
        File.WriteAllText(Path.Combine(lockedDirectory, "stale.txt"), "from an earlier turn");

        try
        {
            File.SetUnixFileMode(lockedDirectory, UnixFileMode.None);

            using var workspace = TempWorkspace.Create(chatWorkingDir);
            Assume.That(Directory.Exists(lockedDirectory), Is.True, "the directory could be removed all the same");

            File.WriteAllText(Path.Combine(workspace.OutputDirectory, "fresh.txt"), "from this turn");
            var collectedNames = workspace.CollectOutputFiles().Select(file => file.FileName).ToList();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(workspace.StaleOutputFiles, Is.Empty);
                Assert.That(collectedNames, Has.Count.EqualTo(1));
                Assert.That(collectedNames, Has.Member("fresh.txt"));
            }
        }
        finally
        {
            if (Directory.Exists(lockedDirectory))
            {
                File.SetUnixFileMode(lockedDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Directory.Delete(chatWorkingDir, recursive: true);
        }
    }

    [Test]
    public void TempDirectory_IsScratchThatIsNeverCollected()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chatWorkingDir);

        try
        {
            using var workspace = TempWorkspace.Create(chatWorkingDir);
            File.WriteAllText(Path.Combine(workspace.OutputDirectory, "delivered.txt"), "deliver me");
            File.WriteAllText(Path.Combine(workspace.TempDirectory, "scratch.bin"), "do not deliver");

            var collectedNames = workspace.CollectOutputFiles().Select(file => file.FileName).ToList();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Directory.Exists(workspace.TempDirectory), Is.True);
                Assert.That(workspace.TempDirectory, Is.Not.EqualTo(workspace.OutputDirectory));
                Assert.That(collectedNames, Has.Count.EqualTo(1));
                Assert.That(collectedNames, Has.Member("delivered.txt"));
            }
        }
        finally
        {
            if (Directory.Exists(chatWorkingDir))
            {
                Directory.Delete(chatWorkingDir, recursive: true);
            }
        }
    }
}
