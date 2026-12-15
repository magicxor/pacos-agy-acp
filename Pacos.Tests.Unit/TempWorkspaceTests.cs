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
    /// The agent names the output directory in every call that delivers a file. A path that
    /// changed from turn to turn could be taken from an earlier turn of the conversation, and
    /// the file would be lost there; one path per chat cannot be mixed up.
    /// </summary>
    [Test]
    public void OutputDirectory_IsTheSameForEveryTurnOfAChat()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));

        try
        {
            string firstOutputDirectory;
            string firstTurnDirectory;
            using (var first = TempWorkspace.Create(chatWorkingDir))
            {
                firstOutputDirectory = first.OutputDirectory;
                firstTurnDirectory = first.TurnDirectory;
            }

            using var second = TempWorkspace.Create(chatWorkingDir);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(firstOutputDirectory, Is.EqualTo(Path.Combine(chatWorkingDir, "output")));
                Assert.That(second.OutputDirectory, Is.EqualTo(firstOutputDirectory));
                Assert.That(second.TurnDirectory, Is.Not.EqualTo(firstTurnDirectory));
                Assert.That(second.OutputDirectory, Does.Not.StartWith(second.TurnDirectory));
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
    /// the middle of. What arrives after the turn must not go out with the next one.
    /// </summary>
    [Test]
    public void Create_EmptiesTheOutputDirectoryOfWhatWasLeftThere()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        var outputDirectory = Path.Combine(chatWorkingDir, "output");
        Directory.CreateDirectory(Path.Combine(outputDirectory, "nested"));
        File.WriteAllText(Path.Combine(outputDirectory, "late.png"), "arrived after its turn");
        File.WriteAllText(Path.Combine(outputDirectory, "nested", "late.txt"), "arrived after its turn");

        try
        {
            using var workspace = TempWorkspace.Create(chatWorkingDir);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Directory.GetFileSystemEntries(workspace.OutputDirectory), Is.Empty);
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
    public void Dispose_EmptiesTheOutputDirectoryAndKeepsIt()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));

        try
        {
            string outputDirectory;
            using (var workspace = TempWorkspace.Create(chatWorkingDir))
            {
                outputDirectory = workspace.OutputDirectory;
                Directory.CreateDirectory(Path.Combine(outputDirectory, "nested"));
                File.WriteAllText(Path.Combine(outputDirectory, "delivered.txt"), "deliver me");
                File.WriteAllText(Path.Combine(outputDirectory, "nested", "delivered.txt"), "deliver me too");
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Directory.Exists(outputDirectory), Is.True);
                Assert.That(Directory.GetFileSystemEntries(outputDirectory), Is.Empty);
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
    public void TempDirectory_IsScratchThatIsNeverCollectedAndIsDeletedOnDispose()
    {
        var chatWorkingDir = Path.Combine(Path.GetTempPath(), "pacos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(chatWorkingDir);

        try
        {
            string turnDirectory;
            IReadOnlyList<string> collectedNames;

            using (var workspace = TempWorkspace.Create(chatWorkingDir))
            {
                turnDirectory = workspace.TurnDirectory;

                using (Assert.EnterMultipleScope())
                {
                    Assert.That(Directory.Exists(workspace.TempDirectory), Is.True);
                    Assert.That(workspace.TempDirectory, Does.StartWith(workspace.TurnDirectory));
                    Assert.That(workspace.TempDirectory, Is.Not.EqualTo(workspace.OutputDirectory));
                }

                File.WriteAllText(Path.Combine(workspace.OutputDirectory, "delivered.txt"), "deliver me");
                File.WriteAllText(Path.Combine(workspace.TempDirectory, "scratch.bin"), "do not deliver");

                collectedNames = workspace.CollectOutputFiles().Select(file => file.FileName).ToList();
            }

            using (Assert.EnterMultipleScope())
            {
                // Only the output file is collected; the temp file is never sent to the user.
                Assert.That(collectedNames, Has.Count.EqualTo(1));
                Assert.That(collectedNames, Has.Member("delivered.txt"));
                Assert.That(collectedNames, Has.No.Member("scratch.bin"));
                // The whole turn directory (temp included) is removed on disposal.
                Assert.That(Directory.Exists(turnDirectory), Is.False);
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
