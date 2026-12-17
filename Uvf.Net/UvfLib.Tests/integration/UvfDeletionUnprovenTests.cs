using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Folders that a listing rejects, on storages of all kinds. Where a link looks like a folder, such a one may be the
    /// folder of a live entry, so nothing is deleted unless it leads to something that is deleted anyway.
    /// </summary>
    [TestClass]
    public class UvfDeletionUnprovenTests
    {
        private const EnumStorageType Local = EnumStorageType.Local;
        private const EnumStorageType Sftp = EnumStorageType.SSH;
        private const EnumStorageType Rclone = EnumStorageType.Rclone;

        [TestInitialize]
        public void RequireUnixPaths()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("The storage in this test needs Unix paths.");
            }
        }

        [TestMethod]
        [DataRow("link")]
        [DataRow("copy")]
        [DataRow("damaged")]
        [DataRow("ambiguous")]
        [DataRow("parent")]
        [DataRow("symlink")]
        public async Task DeleteDirectory_RejectedFolderMayBeInUse_ThrowsBeforeTheFirstChange(string kind)
        {
            await using RecordedVault vault = await CreateAsync(Rclone);
            await vault.Manager.CreateDirectoryAsync("/Q");
            StoredDirectory live = await StoredDirectory.CreateAsync(vault, "/Q/def");
            await vault.Manager.WriteAllBytesAsync("/Q/def/file", Content);
            StoredDirectory deleted = await StoredDirectory.CreateAsync(vault, "/P");
            await vault.Manager.WriteAllBytesAsync("/P/file", Content);
            StoredDirectory inner = await StoredDirectory.CreateAsync(vault, "/P/in");
            string folder = Path.Combine(inner.Content, Path.GetFileName(live.Folder));
            switch (kind)
            {
                case "link":
                    Directory.CreateSymbolicLink(folder, live.Folder);
                    break;
                case "parent":
                    Directory.CreateSymbolicLink(folder, deleted.Folder);
                    break;
                case "symlink":
                    await Decorator(vault).CreateSymlinkAsync("/link", "target");
                    string file = vault.PhysicalFiles().Single(path => Path.GetFileName(path) == "symlink.uvf");
                    Directory.CreateSymbolicLink(folder, Path.GetDirectoryName(file)!);
                    break;
                default:
                    live.CopyFolderTo(folder);
                    break;
            }

            if (kind == "damaged")
            {
                File.WriteAllBytes(Path.Combine(folder, "dir.uvf"), new byte[10]);
            }

            if (kind == "ambiguous")
            {
                File.WriteAllBytes(Path.Combine(folder, "symlink.uvf"), new byte[10]);
            }

            var before = Snapshot(vault);

            string message = await GetErrorAsync(() => vault.Manager.DeleteDirectoryAsync("/P"));

            StringAssert.Contains(message, Path.GetFileName(folder));
            AssertUnchanged(before, vault);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/Q/def/file"));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/P/file"));
        }

        [TestMethod]
        [DataRow(Local, "/P/abc", "/P/abc")]
        [DataRow(Sftp, "/P/abc", "/P/abc")]
        [DataRow(Rclone, "/P/abc", "/P/abc")]
        [DataRow(Rclone, "/P/abc", "/P/x/abc")]
        [DataRow(Rclone, "/P/x/abc", "/P/y/abc")]
        [DataRow(Rclone, "/P/y/abc", "/P/x/abc")]
        public async Task DeleteDirectory_ConflictingCopyOfWhatIsDeletedToo_Works(EnumStorageType type, string copied, string moved)
        {
            await using RecordedVault vault = await CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            var before = Snapshot(vault);
            foreach (string path in new[] { "/P", "/P/x", "/P/y" })
            {
                await vault.Manager.CreateDirectoryAsync(path);
            }

            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, copied);
            await vault.Manager.WriteAllBytesAsync(copied + "/file", Content);
            directory.CopyFolderTo(directory.ConflictingName);
            await Decorator(vault).CreateSymlinkAsync("/P/link", "target");
            string symlink = Path.GetDirectoryName(vault.PhysicalFiles().Single(path => Path.GetFileName(path) == "symlink.uvf"))!;
            var copy = new StoredDirectory(symlink, string.Empty);
            copy.CopyFolderTo(copy.ConflictingName);
            if (moved != copied)
            {
                await vault.Manager.MoveAsync(copied, moved, overwrite: false);
            }

            await vault.Manager.DeleteDirectoryAsync("/P");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        [DataRow("/P/x/abc", "/P/y/abc")]
        [DataRow("/P/y/abc", "/P/x/abc")]
        public async Task DeleteDirectory_LinkToWhatIsDeletedToo_LeavesNoContent(string path, string other)
        {
            await using RecordedVault vault = await CreateAsync(Rclone);
            foreach (string parent in new[] { "/P", "/P/x", "/P/y" })
            {
                await vault.Manager.CreateDirectoryAsync(parent);
            }

            StoredDirectory target = await StoredDirectory.CreateAsync(vault, path);
            await vault.Manager.WriteAllBytesAsync(path + "/file", Content);
            StoredDirectory place = await StoredDirectory.CreateAsync(vault, other);
            string link = Path.Combine(Path.GetDirectoryName(place.Folder)!, Path.GetFileName(target.Folder));
            Directory.CreateSymbolicLink(link, target.Folder);

            // Afterwards the link leads nowhere, and this storage cannot delete it.
            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/P"));

            Assert.IsFalse(Directory.Exists(target.Content));
            File.Delete(link);
            await vault.Manager.DeleteDirectoryAsync("/P");
            Assert.AreEqual(1, VaultTree.ContentDirectories(vault).Length, "Only the root is left.");
        }

        [TestMethod]
        [DataRow(Rclone, "dir (1).uvf", false)]
        [DataRow(Rclone, ".DS_Store", false)]
        [DataRow(Rclone, ".DS_Store", true)]
        [DataRow(Sftp, "link", false)]
        [DataRow(Sftp, "link", true)]
        public async Task DeleteDirectory_EntryFolderCannotBeDeleted_LeavesWorkingDirectory(EnumStorageType type, string name, bool isNested)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/P");
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/P/abc");
            await vault.Manager.WriteAllBytesAsync("/P/abc/file", Content);
            string foreign = Path.Combine(directory.Folder, name);
            File.CreateSymbolicLink(foreign, host.FilePath);
            var before = await VaultTree.ReadAsync(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync(isNested ? "/P" : "/P/abc"));

            CollectionAssert.AreEqual(before.ToArray(), (await VaultTree.ReadAsync(vault)).ToArray());
            host.AssertUnchanged();
            File.Delete(foreign);
            await vault.Manager.DeleteDirectoryAsync("/P");
        }

        [TestMethod]
        [DataRow(Local, false)]
        [DataRow(Local, true)]
        [DataRow(Sftp, false)]
        [DataRow(Rclone, false)]
        [DataRow(Rclone, true)]
        public async Task DeleteOrReplace_ContentDirectoryIsOfAnotherOne_ThrowsAndLeavesIt(EnumStorageType type, bool isReplaced)
        {
            await using RecordedVault vault = await CreateAsync(type);
            StoredDirectory live = await StoredDirectory.CreateAsync(vault, "/live");
            if (!isReplaced)
            {
                await vault.Manager.WriteAllBytesAsync("/live/file", Content);
            }

            await vault.Manager.CreateDirectoryAsync("/source");
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");

            // What a mount shows that follows links itself.
            Directory.Delete(directory.Content, recursive: true);
            Directory.CreateDirectory(directory.Content);
            foreach (string file in Directory.GetFiles(live.Content))
            {
                File.Copy(file, Path.Combine(directory.Content, Path.GetFileName(file)));
            }

            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => isReplaced
                ? vault.Manager.MoveAsync("/source", "/dir", overwrite: true)
                : vault.Manager.DeleteDirectoryAsync("/dir"));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ReadDir_ConflictingCopyWhereLinksLookLikeFolders_IsLeftAlone(bool isDirectory)
        {
            await using RecordedVault vault = await CreateAsync(Rclone);
            string name = new('n', 180);
            await (isDirectory ? vault.Manager.CreateDirectoryAsync("/" + name) : vault.Manager.WriteAllBytesAsync("/" + name, Content));
            string node = vault.PhysicalFiles().Concat(vault.PhysicalFolders())
                .Single(path => path.EndsWith(".shortened.uvf", StringComparison.Ordinal));
            string link = node.Insert(node.Length - ".uvf".Length, " (conflicted copy)");
            Directory.CreateSymbolicLink(link, node);
            var before = Snapshot(vault);

            Assert.AreEqual(1, (await vault.Manager.ListDirectoryAsync("/")).Count());

            AssertUnchanged(before, vault);
        }

        private static Task<RecordedVault> CreateAsync(EnumStorageType type) => RecordedVault.CreateAsync(
            TestVaultFormat.Uvf, wrap: storage => type == Local ? storage : LinkFollowingStorage.Wrap(storage, type));

        private static async Task<string> GetErrorAsync(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (IOException ex)
            {
                return ex.Message;
            }

            throw new AssertFailedException("No exception.");
        }
    }
}
