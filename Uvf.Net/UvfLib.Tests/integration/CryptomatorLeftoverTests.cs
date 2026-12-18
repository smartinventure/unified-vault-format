using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// What an interrupted deletion of a Cryptomator v8 directory leaves (a folder with a retired dir.c9r) is cleared only
    /// as far as it is surely the vault's: a content directory whose dirid.c9r names another directory stays.
    /// </summary>
    [TestClass]
    public class CryptomatorLeftoverTests
    {
        public static System.Collections.Generic.IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task CreateDirectory_OverALeftoverWhoseContentNamesAnotherDirectory_KeepsThatContent(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string content = await LeaveDeletionWhoseContentNamesAnotherAsync(vault, "/a");

            await vault.Manager.CreateDirectoryAsync("/a");

            Assert.IsTrue(await vault.Stored.DirectoryExistsAsync(content), "the content directory of another directory");
            CollectionAssert.AreEqual(new[] { "/a/", "/b/" }, await vault.TreeAsync());
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task DeleteDirectory_HoldingALeftoverWhoseContentNamesAnotherDirectory_KeepsThatContent(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/p");
            string content = await LeaveDeletionWhoseContentNamesAnotherAsync(vault, "/p/a");

            await vault.Manager.DeleteDirectoryAsync("/p");

            Assert.IsTrue(await vault.Stored.DirectoryExistsAsync(content), "the content directory of another directory");
            CollectionAssert.AreEqual(new[] { "/b/" }, await vault.TreeAsync());
        }

        /// <summary>As <c>mkdir -p</c>: what an interrupted deletion left at any level on the way is cleared.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task CreateDirectory_WithParents_ClearsALeftoverOnTheWay(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            (string folder, string content) = await vault.CreateDirectoryFoldersAsync("/a/b");
            await RetireAsync(vault, folder);

            await vault.Manager.CreateDirectoryAsync("/a/b/c");

            CollectionAssert.AreEqual(new[] { "/a/", "/a/b/", "/a/b/c/" }, await vault.TreeAsync());
            Assert.IsFalse(await vault.Stored.DirectoryExistsAsync(content), "the content directory of the deleted /a/b");
            Assert.IsFalse((await vault.StoredAsync()).Any(IsRetired), "a retired dir.c9r is left");
        }

        /// <summary>
        /// Creates <paramref name="path"/> and /b, gives the content directory of <paramref name="path"/> the dirid.c9r of /b,
        /// as a link that cannot be recognized would show it, and retires its dir.c9r, as an interrupted deletion does.
        /// Returns that content directory.
        /// </summary>
        private static async Task<string> LeaveDeletionWhoseContentNamesAnotherAsync(CryptomatorTestVault vault, string path)
        {
            (string folder, string content) = await vault.CreateDirectoryFoldersAsync(path);
            (_, string other) = await vault.CreateDirectoryFoldersAsync("/b");
            await vault.Stored.DeleteAsync($"{content}/{CryptomatorFolderFiles.DirectoryIdBackup}");
            await vault.CopyStoredFileAsync($"{other}/{CryptomatorFolderFiles.DirectoryIdBackup}", $"{content}/{CryptomatorFolderFiles.DirectoryIdBackup}");
            await RetireAsync(vault, folder);
            return content;
        }

        private static Task RetireAsync(CryptomatorTestVault vault, string folder)
            => vault.Stored.MoveAsync(
                $"{folder}/{CryptomatorFolderFiles.Directory}", $"{folder}/{CryptomatorFolderFiles.NewRetiredName()}", overwrite: false);

        private static bool IsRetired(string stored) => CryptomatorFolderFiles.IsRetired(Path.GetFileName(stored));
    }
}
