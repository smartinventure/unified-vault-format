using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.CryptomatorV8;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The folder of a long name is called as Cryptomator calls it, with the "=" at the end of the hash. Up to
    /// 2.0.0-beta.4 it was missing; such folders are still found.
    /// </summary>
    [TestClass]
    public class CryptomatorShortenedNameTests
    {
        /// <summary>An encrypted name and its folder, both written by Cryptomator CLI 0.7.1.</summary>
        private const string CryptomatorLongName =
            "mAPpIFAqtMAinQ1Y2t89k8LYVmAi_MBANU2A5qcjVF7g0V8fVFjdEffaEwrpSGUd4nvPAwdZ114GEHG8XcdbEjhQfShUtjRcr5WGCZNtyuF7I_4yKCrlqwHoFtBkjM3yyJdOMoO_rdWRdLTLu06mg2sjRX72Yl8zZWCP9gmDo8wZR9qfktajI5Nx8jbcukZEbWFhKVXzXKKmUfxlmDl8Gzsk0aJ3uL_Web5niaiS2_cYCAs6_0gQNJbu2VBUCzKVNR_nRfivrHxt8hAsLAcA6YGX9nE=.c9r";
        private const string CryptomatorFolder = "9uoNC7wd3me6WScC8feVWt9aPss=.c9s";

        private const string Padding = "=.c9s";
        private const string NoPadding = ".c9s";
        private static readonly string LongName = new('n', 180);
        private static readonly string OtherLongName = new('o', 180);

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        public void ShortenedName_OfANameFromCryptomator_IsCryptomatorsFolder()
        {
            Assert.AreEqual(CryptomatorFolder, NameShorteningHelper.CreateShortenedDirectoryName(CryptomatorLongName));
            Assert.IsTrue(NameShorteningHelper.ValidateShortenedName(CryptomatorFolder, CryptomatorLongName));
            Assert.IsTrue(NameShorteningHelper.ValidateShortenedName(CryptomatorFolder.Replace(Padding, NoPadding), CryptomatorLongName));
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task FolderWithoutPadding_IsReadWrittenAndDeleted(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync($"/{LongName}");
            await vault.WriteAsync($"/{LongName}/{LongName}");
            await vault.WriteAsync($"/{OtherLongName}");
            await RemovePaddingAsync(vault);

            CollectionAssert.AreEqual(
                new[] { $"/{LongName}/", $"/{LongName}/{LongName}=0102030405", $"/{OtherLongName}=0102030405" }, await vault.TreeAsync());

            await vault.WriteAsync($"/{OtherLongName}", [9]);
            await vault.Manager.CreateDirectoryAsync($"/{LongName}");
            CollectionAssert.AreEqual(
                new[] { $"/{LongName}/", $"/{LongName}/{LongName}=0102030405", $"/{OtherLongName}=09" }, await vault.TreeAsync());
            Assert.AreEqual(0, (await FoldersAsync(vault)).Count(folder => folder.EndsWith(Padding + "/", StringComparison.Ordinal)), "a second folder for a name");

            await vault.Manager.DeleteFileAsync($"/{OtherLongName}");
            await vault.Manager.DeleteDirectoryAsync($"/{LongName}");
            Assert.AreEqual(0, (await vault.TreeAsync()).Length);
            Assert.AreEqual(0, (await FoldersAsync(vault)).Length);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task FolderWithoutPadding_Renamed_IsStoredAsCryptomatorDoes(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/d");
            await vault.WriteAsync($"/{LongName}");
            await vault.Manager.CreateDirectoryAsync($"/{OtherLongName}");
            await RemovePaddingAsync(vault);

            await vault.Storage.MoveAsync($"/{LongName}", $"/d/{LongName}", overwrite: false);
            await vault.Storage.MoveAsync($"/{OtherLongName}", $"/d/{OtherLongName}", overwrite: false);

            CollectionAssert.AreEqual(
                new[] { "/d/", $"/d/{LongName}=0102030405", $"/d/{OtherLongName}/" }, await vault.TreeAsync());
            string[] folders = await FoldersAsync(vault);
            Assert.AreEqual(2, folders.Length);
            Assert.IsTrue(folders.All(folder => folder.EndsWith(Padding + "/", StringComparison.Ordinal)), string.Join('\n', folders));
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        private static async Task<string[]> FoldersAsync(CryptomatorTestVault vault)
            => (await vault.StoredAsync()).Where(path => path.EndsWith(".c9s/", StringComparison.Ordinal)).ToArray();

        /// <summary>Gives every folder of a long name the name it got up to 2.0.0-beta.4.</summary>
        private static async Task RemovePaddingAsync(CryptomatorTestVault vault)
        {
            foreach (string folder in (await FoldersAsync(vault)).Select(path => path.TrimEnd('/')).Where(path => path.EndsWith(Padding, StringComparison.Ordinal)))
            {
                string old = folder[..^Padding.Length] + NoPadding;
                await vault.CopyStoredFolderAsync(folder, old);
                foreach (FileObject item in await vault.Stored.ReadDirAsync(folder))
                {
                    await vault.Stored.DeleteAsync($"{folder}/{System.IO.Path.GetFileName(item.Filename)}");
                }

                await vault.Stored.DeleteDirectoryAsync(folder);
            }
        }
    }
}
