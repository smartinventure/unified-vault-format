using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// How the listing of a Cryptomator v8 vault reads the name.c9s of a long name: at most 10 KiB, as cryptofs
    /// (LongFileNameProvider, MAX_FILENAME_BUFFER_SIZE), all of it even from a storage that reads less than asked for, and
    /// only an unusable name hides the entry, never an error of the storage.
    /// </summary>
    [TestClass]
    public class CryptomatorNameFileTests
    {
        private const int CryptofsLimit = 10 * 1024;
        private const string Short = "/short";

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        public static IEnumerable<object[]> Sizes =>
            from object[] kind in CryptomatorTestVault.Kinds
            from int size in new[] { CryptofsLimit + 1, 1024 * 1024 }
            select new object[] { kind[0], size };

        [TestMethod]
        [DynamicData(nameof(Sizes))]
        public async Task Listing_NameFileLargerThanCryptofsReads_LeavesOnlyThatEntryOut(EnumStorageType type, int size)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            await PadNameFileAsync(vault, size);
            long asked = 0;
            vault.Recorder.BeforeRead = (path, count) => asked = path.EndsWith(CryptomatorFolderFiles.InflatedName, StringComparison.Ordinal) ? Math.Max(asked, count) : asked;

            CollectionAssert.AreEqual(new[] { Short + "=0102030405" }, await vault.TreeAsync());
            Assert.IsTrue(asked <= CryptofsLimit + 1, $"asked for {asked} bytes");
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_NameFileOfCryptofsLimit_IsListed(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            await PadNameFileAsync(vault, CryptofsLimit);

            CollectionAssert.AreEqual(new[] { $"/{CryptomatorTree.LongName}=0102030405", Short + "=0102030405" }, await vault.TreeAsync());
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_StorageReadsFewerBytesThanAsked_ReadsTheWholeName(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            vault.Recorder.LimitRead = (path, count) => path.EndsWith(CryptomatorFolderFiles.InflatedName, StringComparison.Ordinal) ? Math.Min(count, 7) : count;

            CollectionAssert.AreEqual(new[] { $"/{CryptomatorTree.LongName}=0102030405", Short + "=0102030405" }, await vault.TreeAsync());
        }

        /// <summary>A storage that throws an <see cref="ArgumentException"/> while name.c9s is read fails the listing, as any other storage error.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_StorageThrowsArgumentExceptionOnTheNameFile_Throws(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            vault.Recorder.BeforePath = (name, path) =>
            {
                if (name == nameof(IStorage.ReadAsync) && path.EndsWith(CryptomatorFolderFiles.InflatedName, StringComparison.Ordinal))
                {
                    throw new ArgumentException("storage error");
                }
            };

            await Assert.ThrowsExceptionAsync<ArgumentException>(() => vault.Manager.ListDirectoryAsync("/"));
            vault.Recorder.BeforePath = null;
            Assert.AreEqual(2, (await vault.TreeAsync()).Length);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Listing_NameFileThatDoesNotDecrypt_LeavesOnlyThatEntryOut(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CreateAsync(type);
            string nameFile = await NameFileAsync(vault);
            await StorageFileContent.WriteAsync(vault.Stored, nameFile, Encoding.UTF8.GetBytes("not-base64!.c9r"));

            CollectionAssert.AreEqual(new[] { Short + "=0102030405" }, await vault.TreeAsync());
        }

        /// <summary>
        /// A long-named directory whose name.c9s is larger than 4 KiB but within the limit is listed, and deleting its parent
        /// deletes it with its content: no content directory is left behind.
        /// </summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Deleting_DirectoryWithALargeNameFile_LeavesNoContentBehind(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] empty = await vault.StoredAsync();
            string directory = "/top/" + CryptomatorTree.LongName;
            await vault.Manager.CreateDirectoryAsync(directory);
            await vault.WriteAsync(directory + "/inner");
            await PadNameFileAsync(vault, 6 * 1024);

            CollectionAssert.AreEqual(new[] { directory + "/", $"{directory}/inner=0102030405" }, await vault.TreeAsync("/top"));
            await vault.Manager.DeleteDirectoryAsync("/top");

            // The two-letter folders of the content directories stay, as in any deletion; nothing is in them.
            string[] left = (await vault.StoredAsync()).Except(empty).ToArray();
            Assert.IsTrue(left.All(path => System.Text.RegularExpressions.Regex.IsMatch(path, "^/d/[A-Z2-7]{2}/$")), string.Join(" | ", left));
        }

        private static async Task<CryptomatorTestVault> CreateAsync(EnumStorageType type)
        {
            CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteLongAsync("/" + CryptomatorTree.LongName);
            await vault.WriteAsync(Short);
            return vault;
        }

        private static async Task<string> NameFileAsync(CryptomatorTestVault vault)
            => (await vault.StoredAsync()).Single(path => path.EndsWith("/" + CryptomatorFolderFiles.InflatedName, StringComparison.Ordinal));

        /// <summary>The name.c9s keeps its name and gets white space behind it, which the name's trimming takes away.</summary>
        private static async Task PadNameFileAsync(CryptomatorTestVault vault, int size)
        {
            string nameFile = await NameFileAsync(vault);
            byte[] name = await StorageFileContent.ReadAsync(vault.Stored, nameFile);
            byte[] padded = name.Concat(Enumerable.Repeat((byte)' ', size - name.Length)).ToArray();
            await StorageFileContent.WriteAsync(vault.Stored, nameFile, padded);
        }
    }
}
