using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Where links cannot be recognized (rclone), a file that is not the vault's may be a link, so an empty Cryptomator v8
    /// directory whose folder holds one is refused before the first change: it is not retired and then left half deleted.
    /// </summary>
    [TestClass]
    public class CryptomatorEmptyDirectoryForeignFileTests
    {
        private const string Foreign = "notes.txt";

        [TestMethod]
        [DataRow(EnumStorageType.Rclone)]
        public async Task DeleteEmptyDirectory_ForeignFileInItsFolder_ThrowsBeforeTheFirstChange(EnumStorageType type)
        {
            await using RecordedVault vault = await CreateAsync(type);
            await CreateWithForeignFileAsync(vault, "/a");
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteEmptyDirectoryAsync("/a"));

            AssertUnchanged(before, vault);
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/a"));
        }

        [TestMethod]
        [DataRow(EnumStorageType.Rclone)]
        public async Task MoveDirectory_OverAnEmptyDirectoryWithAForeignFile_ThrowsBeforeTheFirstChange(EnumStorageType type)
        {
            await using RecordedVault vault = await CreateAsync(type);
            await CreateWithForeignFileAsync(vault, "/a");
            await vault.Manager.CreateDirectoryAsync("/b");
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.MoveAsync("/b", "/a", overwrite: true));

            AssertUnchanged(before, vault);
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/a"));
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/b"));
        }

        /// <summary>Creates an empty directory and puts a file into its folder next to the dir.c9r.</summary>
        private static async Task CreateWithForeignFileAsync(RecordedVault vault, string path)
        {
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(path);
            string folder = vault.PhysicalFolders().Except(before).Single(item => File.Exists(Path.Combine(item, "dir.c9r")));
            await File.WriteAllTextAsync(Path.Combine(folder, Foreign), "not the vault's");
        }

        private static Task<RecordedVault> CreateAsync(EnumStorageType type) => RecordedVault.CreateAsync(
            TestVaultFormat.Cryptomator, wrap: storage => LinkFollowingStorage.Wrap(storage, type));
    }
}
