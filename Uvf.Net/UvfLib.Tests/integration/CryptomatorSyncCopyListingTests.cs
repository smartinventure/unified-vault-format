using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The copies a sync service makes when two versions meet (<c>name (1).c9r</c>) have names that don't decrypt. A
    /// listing leaves them out, as Cryptomator does, instead of failing.
    /// </summary>
    [TestClass]
    public class CryptomatorSyncCopyListingTests
    {
        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReadDir_CopyOfTheDirectoryIdBackup_IsLeftOut(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string content = await vault.CreateDirectoryAsync("/a");
            await vault.WriteAsync("/a/f");
            await vault.CopyStoredFileAsync($"{content}/dirid.c9r", $"{content}/dirid (1).c9r");

            CollectionAssert.AreEqual(new[] { "/a/", "/a/f=0102030405" }, await vault.TreeAsync());
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReadDir_CopiesOfAFileAndADirectory_AreLeftOut(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string content = await vault.CreateDirectoryAsync("/a");
            string[] before = await vault.StoredAsync();
            await vault.WriteAsync("/a/f");
            string file = (await vault.StoredAsync()).Except(before).Single();
            (string folder, _) = await vault.CreateDirectoryFoldersAsync("/a/d");
            await vault.CopyStoredFileAsync(file, ConflictCopyOf(file));
            await vault.CopyStoredFolderAsync(folder, ConflictCopyOf(folder));

            CollectionAssert.AreEqual(new[] { "/a/", "/a/d/", "/a/f=0102030405" }, await vault.TreeAsync());
            StringAssert.StartsWith(file, content + "/");
        }

        /// <summary>The name a sync service gives the copy of an entry when two versions meet.</summary>
        private static string ConflictCopyOf(string path) => path[..^4] + " (1)" + path[^4..];
    }
}
