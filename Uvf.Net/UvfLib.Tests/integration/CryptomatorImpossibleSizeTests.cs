using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;
using UvfLib.Tests.Uvf;
using UvfLib.Vault;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A Cryptomator file whose ciphertext has a size no file can have (a torn write, a sync client) is shown with size 0,
    /// as cryptofs does, instead of failing the listing of its whole folder. Reading one shorter than its header still
    /// reports the damage; one whose last block is torn reads without that block, as before and as in cryptofs.
    /// </summary>
    [TestClass]
    public class CryptomatorImpossibleSizeTests
    {
        // 68 bytes of header and 12 of a first block, which has 28 bytes of overhead.
        private const int TornBlockSize = 80;
        private const int ShorterThanHeaderSize = 10;

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReadDir_FilesWithImpossibleSizes_ListedWithSizeZero(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await PrepareAsync(vault);

            Dictionary<string, long> sizes = (await vault.Storage.ReadDirAsync("/a"))
                .ToDictionary(entry => Path.GetFileName(entry.Filename), entry => entry.Size);

            Assert.AreEqual(5, sizes["f"]);
            Assert.AreEqual(0, sizes["torn"]);
            Assert.AreEqual(0, sizes["short"]);
            Assert.AreEqual(3, sizes.Count);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task GetFileInfo_ImpossibleSize_SizeZero(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await PrepareAsync(vault);

            Assert.AreEqual(0, (await vault.Storage.TryGetFileInfoAsync("/a/torn"))!.Size);
            Assert.AreEqual(0, (await vault.Storage.GetFileInfoAsync("/a/short")).Size);
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Read_ShorterThanHeader_Damaged(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await PrepareAsync(vault);

            IOException error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.ReadAsync("/a/short"));

            // What the C ABI maps to VAULT_CORRUPTED.
            Assert.IsTrue(Chain(error).Any(e => e is DamagedFileException), error.ToString());
        }

        [TestMethod]
        public async Task ReadDir_ImpossibleSize_WarningNamesOnlyTheCiphertextName()
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(EnumStorageType.Memory);
            string torn = (await PrepareAsync(vault)).Torn;
            byte[] masterkey = await StorageFileContent.ReadAsync(vault.Stored, "/masterkey.cryptomator");
            using VaultHandler handler = VaultHandler.LoadCryptomatorV8Vault(masterkey, Encoding.UTF8.GetBytes(CryptomatorTestVault.TestPassword));
            var logger = new RecordingLogger();
            var decorator = new CryptomatorStorageDecorator(vault.Stored, handler, VaultManager.StorageRoot, logger);

            await decorator.ReadDirAsync("/a");

            string warning = logger.Entries.Single(entry => entry.Contains(Path.GetFileName(torn), StringComparison.Ordinal));
            StringAssert.Contains(warning, "size");
            foreach (string entry in logger.Entries)
            {
                Assert.IsFalse(entry.Contains("torn", StringComparison.Ordinal), "The cleartext name is logged.");
                Assert.IsFalse(entry.Contains("/a", StringComparison.Ordinal), "The cleartext path is logged.");
            }
        }

        private static IEnumerable<Exception> Chain(Exception? error)
        {
            for (; error is not null; error = error.InnerException)
            {
                yield return error;
            }
        }

        // /a holds f (5 bytes), torn (a torn first block) and short (shorter than a header).
        private static async Task<(string Torn, string Short)> PrepareAsync(CryptomatorTestVault vault)
        {
            await vault.CreateDirectoryAsync("/a");
            await vault.WriteAsync("/a/f");
            string torn = await WriteStoredAsync(vault, "/a/torn", TornBlockSize);
            string shorter = await WriteStoredAsync(vault, "/a/short", ShorterThanHeaderSize);
            return (torn, shorter);
        }

        // Writes the file, then cuts its ciphertext to the size. Returns the stored file.
        private static async Task<string> WriteStoredAsync(CryptomatorTestVault vault, string path, int size)
        {
            string[] before = await vault.StoredAsync();
            await vault.WriteAsync(path, new byte[100]);
            string stored = (await vault.StoredAsync()).Except(before).Single();
            byte[] content = await StorageFileContent.ReadAsync(vault.Stored, stored);
            await vault.Stored.DeleteAsync(stored);
            await StorageFileContent.WriteAsync(vault.Stored, stored, content[..size]);
            return stored;
        }
    }
}
