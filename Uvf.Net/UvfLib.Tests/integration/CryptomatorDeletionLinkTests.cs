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
    /// Links of the file system inside a Cryptomator v8 vault: deleting a directory never deletes what they point to, also
    /// on a storage that shows the target in place of the link (rclone).
    /// </summary>
    [TestClass]
    public class CryptomatorDeletionLinkTests
    {
        [TestInitialize]
        public void RequireSymbolicLinks()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Creating symbolic links needs a privilege on Windows.");
            }
        }

        [TestMethod]
        [DataRow(EnumStorageType.Local, false)]
        [DataRow(EnumStorageType.Local, true)]
        [DataRow(EnumStorageType.Rclone, false)]
        [DataRow(EnumStorageType.Rclone, true)]
        public async Task DeleteDirectory_LinkToAFolderOutside_LeavesTheTarget(EnumStorageType type, bool inEntryFolder)
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            var before = Snapshot(vault);
            (_, string content) = await CreateDirectoryAsync(vault, "/dir");
            (string inner, _) = await CreateDirectoryAsync(vault, "/dir/in");
            Directory.CreateSymbolicLink(Path.Combine(inEntryFolder ? inner : content, "evil"), host.Path);

            bool isDeleted = await TryDeleteAsync(vault, "/dir");

            host.AssertUnchanged();
            Assert.IsTrue(isDeleted || type != EnumStorageType.Local, "Deleting a link is possible on a LocalStorage.");
            if (isDeleted)
            {
                AssertUnchanged(before, vault, ignoreEmptyShards: true);
            }
        }

        [TestMethod]
        [DataRow(EnumStorageType.Local)]
        [DataRow(EnumStorageType.Rclone)]
        public async Task DeleteDirectory_LinkToTheFolderOfAnotherDirectory_LeavesThatDirectory(EnumStorageType type)
        {
            await using RecordedVault vault = await CreateAsync(type);
            (string keep, _) = await CreateDirectoryAsync(vault, "/keep");
            await vault.Manager.WriteAllBytesAsync("/keep/h", Content);
            var before = Snapshot(vault);
            (_, string content) = await CreateDirectoryAsync(vault, "/dir");
            Directory.CreateSymbolicLink(Path.Combine(content, Path.GetFileName(keep)), keep);

            bool isDeleted = await TryDeleteAsync(vault, "/dir");

            Assert.IsTrue(isDeleted || type != EnumStorageType.Local, "Deleting a link is possible on a LocalStorage.");
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/keep/h"));
            if (isDeleted)
            {
                AssertUnchanged(before, vault, ignoreEmptyShards: true);
            }
        }

        [TestMethod]
        public async Task DeleteDirectory_ContentDirectoryIsALink_ThrowsBeforeTheFirstChange()
        {
            using var host = new HostFolder();
            await using RecordedVault vault = await CreateAsync(EnumStorageType.Local);
            await CreateDirectoryAsync(vault, "/dir");
            (_, string content) = await CreateDirectoryAsync(vault, "/dir/in");
            await vault.Manager.WriteAllBytesAsync("/dir/in/f", Content);
            host.Take(content);
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            host.AssertUnchanged();
            AssertUnchanged(before, vault);
        }

        /// <summary>Creates one directory; returns its folder with the dir.c9r and its content directory.</summary>
        private static async Task<(string Folder, string Content)> CreateDirectoryAsync(RecordedVault vault, string path)
        {
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(path);
            string[] added = vault.PhysicalFolders().Except(before).ToArray();
            string folder = added.Single(item => File.Exists(Path.Combine(item, "dir.c9r")));
            string content = added.Single(item => File.Exists(Path.Combine(item, "dirid.c9r")));
            return (folder, content);
        }

        private static async Task<bool> TryDeleteAsync(RecordedVault vault, string path)
        {
            try
            {
                await vault.Manager.DeleteDirectoryAsync(path);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        private static Task<RecordedVault> CreateAsync(EnumStorageType type) => RecordedVault.CreateAsync(
            TestVaultFormat.Cryptomator, wrap: storage => type == EnumStorageType.Local ? storage : LinkFollowingStorage.Wrap(storage, type));
    }
}
