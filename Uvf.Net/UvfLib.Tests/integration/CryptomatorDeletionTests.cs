using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.CryptomatorTree;

namespace UvfLib.Tests.integration
{
    /// <summary>Deleting a directory of a Cryptomator v8 vault deletes everything below it, and only that.</summary>
    [TestClass]
    public class CryptomatorDeletionTests
    {
        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DeleteDirectory_TreeWithEveryKindOfEntry_LeavesNothingBehind(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            await vault.WriteAsync("/keep/h");
            string[] before = await StoredWithoutEmptyShardsAsync(vault);
            string[] tree = await vault.TreeAsync();
            await CreateTreeAsync(vault, "/a");

            await vault.Manager.DeleteDirectoryAsync("/a");

            CollectionAssert.AreEqual(tree, await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault));
        }

        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DeleteDirectory_ConflictCopyOfAnotherDirectoryInside_DeletesOnlyTheCopy(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            (string keepFolder, _) = await vault.CreateDirectoryFoldersAsync("/keep");
            await vault.WriteAsync("/keep/h");
            string[] before = await StoredWithoutEmptyShardsAsync(vault);
            (_, string content) = await vault.CreateDirectoryFoldersAsync("/a");
            await vault.CopyStoredFolderAsync(keepFolder, $"{content}/{ConflictCopyName(keepFolder)}");

            await vault.Manager.DeleteDirectoryAsync("/a");

            CollectionAssert.AreEqual(new[] { "/keep/", "/keep/h=0102030405" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault));
        }

        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DeleteDirectory_ParentOfAnInterruptedDeletion_LeavesNothingBehind(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] before = await StoredWithoutEmptyShardsAsync(vault);
            await vault.Manager.CreateDirectoryAsync("/p");
            await CreateTreeAsync(vault, "/p/a");
            await InterruptAfterItLeftTheVaultAsync(vault, "/p/a");

            await vault.Manager.DeleteDirectoryAsync("/p");

            CollectionAssert.AreEqual(Array.Empty<string>(), await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault));
        }

        /// <summary>Cryptomator deletes the content directory first; an interruption there leaves only the folder.</summary>
        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task CreateDirectory_ContentDirectoryIsMissing_GetsAnEmptyOne(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string content = await vault.CreateDirectoryAsync("/a");
            string[] contents = await vault.ContentDirectoriesAsync();
            await vault.Stored.DeleteAsync(content + "/dirid.c9r");
            await vault.Stored.DeleteDirectoryAsync(content);
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/a"));

            await vault.Manager.CreateDirectoryAsync("/a");

            CollectionAssert.AreEqual(new[] { "/a/" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(contents, await vault.ContentDirectoriesAsync());
        }

        /// <summary>The name a sync service gives the copy of an entry when two versions meet.</summary>
        private static string ConflictCopyName(string folder)
        {
            string name = Path.GetFileName(folder);
            return name[..^4] + " (1)" + name[^4..];
        }
    }
}
