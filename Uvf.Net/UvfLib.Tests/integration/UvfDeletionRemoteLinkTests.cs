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
    /// Storages that follow links while deleting: if a link cannot be ruled out, nothing is deleted and an error is reported.
    /// </summary>
    [TestClass]
    public class UvfDeletionRemoteLinkTests
    {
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
        [DataRow(Sftp)]
        [DataRow(Rclone)]
        public async Task DeleteDirectory_WithoutLinks_LeavesNothing(EnumStorageType type)
        {
            await using RecordedVault vault = await CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            var before = Snapshot(vault);
            string longName = new('n', 180);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            StoredDirectory inner = await StoredDirectory.CreateAsync(vault, "/dir/in");
            await vault.Manager.CreateDirectoryAsync($"/dir/in/{longName}");
            await vault.Manager.WriteAllBytesAsync($"/dir/in/{longName}/{longName}2", Content);
            await Decorator(vault).CreateSymlinkAsync("/dir/link", "target");
            inner.CopyFolderTo(inner.ConflictingName);
            File.WriteAllText(Path.Combine(directory.Content, "abc (conflicted copy).uvf"), "x");

            await vault.Manager.DeleteDirectoryAsync("/dir");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        [DataRow(Sftp, "folder", false)]
        [DataRow(Sftp, "file", false)]
        [DataRow(Sftp, "dangling", false)]
        [DataRow(Sftp, "folder", true)]
        [DataRow(Sftp, "file", true)]
        [DataRow(Rclone, "folder", false)]
        [DataRow(Rclone, "folder", true)]
        [DataRow(Rclone, "file", true)]
        public async Task DeleteDirectory_LinkInside_ThrowsAndLeavesTheTarget(EnumStorageType type, string kind, bool inEntryFolder)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateAsync(type);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            StoredDirectory inner = await StoredDirectory.CreateAsync(vault, "/dir/in");
            string target = kind switch
            {
                "folder" => host.Path,
                "file" => host.FilePath,
                _ => Path.Combine(host.Path, "missing"),
            };
            Directory.CreateSymbolicLink(Path.Combine(inEntryFolder ? inner.Folder : directory.Content, "evil"), target);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            host.AssertUnchanged();
        }

        [TestMethod]
        [DataRow(Sftp, 0)]
        [DataRow(Sftp, 1)]
        [DataRow(Rclone, 0)]
        public async Task DeleteDirectory_ContentDirectoryIsLinkToOtherFolder_ThrowsAndLeavesTheTarget(EnumStorageType type, int levelsUp)
        {
            await using RecordedVault vault = await CreateAsync(type);
            StoredDirectory other = await StoredDirectory.CreateAsync(vault, "/other");
            await vault.Manager.WriteAllBytesAsync("/other/file", Content);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");

            // Inside the storage, as SFTP refuses to list what is outside.
            string linked = levelsUp == 0 ? directory.Content : Path.GetDirectoryName(directory.Content)!;
            string target = levelsUp == 0 ? other.Content : Path.Combine(vault.DirectoryPath, "elsewhere");
            if (levelsUp == 0)
            {
                Directory.Delete(linked, recursive: true);
            }
            else
            {
                Directory.Move(linked, target);
            }

            Directory.CreateSymbolicLink(linked, target);
            string[] before = Directory.GetFiles(target, "*", SearchOption.AllDirectories);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            CollectionAssert.AreEquivalent(before, Directory.GetFiles(target, "*", SearchOption.AllDirectories));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/other/file"));
        }

        [TestMethod]
        public async Task DeleteDirectory_EntryIsLinkOnSftp_ThrowsAndLeavesTheTarget()
        {
            await using RecordedVault vault = await CreateAsync(Sftp);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            string target = Path.Combine(vault.DirectoryPath, "elsewhere");
            Directory.Move(directory.Folder, target);
            Directory.CreateSymbolicLink(directory.Folder, target);
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            AssertUnchanged(before, vault);
        }

        private static Task<RecordedVault> CreateAsync(EnumStorageType type)
            => RecordedVault.CreateAsync(TestVaultFormat.Uvf, wrap: storage => LinkFollowingStorage.Wrap(storage, type));
    }
}
