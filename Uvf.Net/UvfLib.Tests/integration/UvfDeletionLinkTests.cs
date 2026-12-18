using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Decorators;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>Links of the file system inside a vault: what they point to is never deleted, moved or written to.</summary>
    [TestClass]
    public class UvfDeletionLinkTests
    {
        private static readonly string LongName = "/" + new string('n', 180);

        [TestMethod]
        [DataRow("folder", false)]
        [DataRow("file", false)]
        [DataRow("dangling", false)]
        [DataRow("folder", true)]
        [DataRow("file", true)]
        [DataRow("dangling", true)]
        public async Task DeleteDirectory_LinkInside_DeletesOnlyTheLink(string kind, bool inEntryFolder)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync("/keep");
            var before = Snapshot(vault);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            StoredDirectory inner = await StoredDirectory.CreateAsync(vault, "/dir/in");
            string target = kind switch
            {
                "folder" => host.Path,
                "file" => host.FilePath,
                _ => Path.Combine(host.Path, "missing"),
            };
            Directory.CreateSymbolicLink(Path.Combine(inEntryFolder ? inner.Folder : directory.Content, "evil"), target);

            await vault.Manager.DeleteDirectoryAsync("/dir");

            host.AssertUnchanged();
            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestInitialize]
        public void RequireSymbolicLinks()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Creating symbolic links needs a privilege on Windows.");
            }
        }

        [TestMethod]
        public async Task DeleteDirectory_NameThatLooksLikePathBehindLink_ThrowsAndLeavesTheTarget()
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            Directory.CreateSymbolicLink(Path.Combine(directory.Content, "evil"), host.Path);
            File.WriteAllText(Path.Combine(directory.Content, "evil\\precious"), "x");

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            host.AssertUnchanged();
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/dir"));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task DeleteDirectory_EntryIsLink_DeletesOnlyTheLink(bool isNested)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync("/keep");
            await vault.Manager.CreateDirectoryAsync("/dir");
            StoredDirectory linked = await StoredDirectory.CreateAsync(vault, isNested ? "/dir/in" : "/linked");
            await vault.Manager.WriteAllBytesAsync(isNested ? "/dir/in/file" : "/linked/file", Content);
            host.Take(linked.Folder);
            string[] content = Directory.GetFiles(linked.Content);

            await vault.Manager.DeleteDirectoryAsync(isNested ? "/dir" : "/linked");

            host.AssertUnchanged();
            Assert.IsFalse(Path.Exists(linked.Folder));
            CollectionAssert.AreEquivalent(content, Directory.GetFiles(linked.Content));
        }

        [TestMethod]
        [DataRow(0, false)]
        [DataRow(1, false)]
        [DataRow(2, false)]
        [DataRow(0, true)]
        public async Task DeleteDirectory_ContentDirectoryBehindLink_Throws(int levelsUp, bool isNested)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync("/dir");
            StoredDirectory inner = await StoredDirectory.CreateAsync(vault, "/dir/in");
            await vault.Manager.WriteAllBytesAsync("/dir/in/file", Content);
            string linked = inner.Content;
            for (int i = 0; i < levelsUp; i++)
            {
                linked = Path.GetDirectoryName(linked)!;
            }

            host.Take(linked);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync(isNested ? "/dir" : "/dir/in"));

            host.AssertUnchanged();
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/dir/in/file"));
        }

        [TestMethod]
        public async Task Move_FolderBehindLink_ThrowsAndChangesNothing()
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync("/source");
            StoredDirectory linked = await StoredDirectory.CreateAsync(vault, "/linked");
            host.Take(linked.Folder);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.MoveAsync("/linked", "/new", overwrite: true));
            await AssertThrowsIOExceptionAsync(() => vault.Manager.MoveAsync("/source", "/linked", overwrite: true));

            host.AssertUnchanged();
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/source/a.txt"));
        }

        [TestMethod]
        [DataRow("create")]
        [DataRow("write")]
        [DataRow("move")]
        [DataRow("symlink")]
        public async Task Create_NameIsLinkToForeignFolder_ThrowsAndWritesNothingThere(string operation)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync("/source");
            StoredDirectory linked = await StoredDirectory.CreateAsync(vault, "/name");
            Directory.Delete(linked.Folder, recursive: true);
            Directory.CreateSymbolicLink(linked.Folder, host.Path);

            await AssertThrowsIOExceptionAsync(() => operation switch
            {
                "create" => vault.Manager.CreateDirectoryAsync("/name"),
                "write" => vault.Manager.WriteAllBytesAsync("/name", Content),
                "move" => vault.Manager.MoveAsync("/source", "/name", overwrite: true),
                _ => Decorator(vault).CreateSymlinkAsync("/name", "target"),
            });

            host.AssertUnchanged();
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/source/a.txt"));
        }

        [TestMethod]
        public async Task DeleteSymlink_FolderIsLink_DeletesOnlyTheLink()
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            UvfStorageDecorator storage = Decorator(vault);
            await storage.CreateSymlinkAsync("/link", "target");
            string folder = Path.GetDirectoryName(vault.PhysicalFiles().Single(path => Path.GetFileName(path) == "symlink.uvf"))!;
            host.Take(folder);

            await storage.DeleteAsync("/link");

            host.AssertUnchanged();
            Assert.IsFalse(Path.Exists(folder));
        }

        [TestMethod]
        public async Task ReadDir_ConflictingCopyIsLink_IsNotMovedOutOfItsFolder()
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateWithDirectoryAsync(LongName);
            string folder = vault.PhysicalFolders().Single(path => path.EndsWith(".shortened.uvf", StringComparison.Ordinal));
            var stored = new StoredDirectory(folder, string.Empty);
            stored.CopyFolderTo(stored.ConflictingName);
            host.Take(stored.ConflictingName);

            Assert.AreEqual(1, (await vault.Manager.ListDirectoryAsync("/")).Count());

            host.AssertUnchanged();
        }
    }
}
