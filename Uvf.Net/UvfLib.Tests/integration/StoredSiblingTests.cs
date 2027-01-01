using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using UvfLib.Master.Common;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// What works on the encrypted files below a vault, such as a cache or a sync tool, can keep a second version of one
    /// under a name that the vault can read.
    /// </summary>
    [TestClass]
    public class StoredSiblingTests
    {
        private const string Password = "stored-sibling-pass-123";
        private const string Mark = " (copy)";
        private readonly string _folder = Directory.CreateTempSubdirectory("uvf-siblings-").FullName;
        private static readonly byte[] Content = [1, 2, 3, 4, 5];

        // Encrypted, 200 characters are shortened in both formats; 140 are not, but with the mark they are in Cryptomator.
        private static readonly string[] Names = ["Brief.txt", new string('n', 140) + ".txt", new string('n', 200) + ".txt"];

        public static IEnumerable<object[]> Cases =>
            from format in Enum.GetValues<TestVaultFormat>()
            from vaultPath in new[] { "/", "/vaults/photos" }
            from folder in new[] { string.Empty, "/outer/inner" }
            from name in Names
            select new object[] { format, vaultPath, folder, name };

        [TestMethod]
        [DynamicData(nameof(Cases))]
        public async Task PrepareSiblingAsync_StoredFile_GivesNameThatTheVaultReads(TestVaultFormat format, string vaultPath, string folder, string name)
        {
            using var storage = await CreateStorageAsync();
            using VaultManager vault = await CreateAsync(format, storage, vaultPath);
            string stored = await CreateFileAsync(vault, storage, folder, name);

            string? sibling = await vault.PrepareSiblingAsync(stored, WithMark);

            Assert.IsNotNull(sibling);
            await StorageFileContent.WriteAsync(storage, sibling, await StorageFileContent.ReadAsync(storage, stored));
            string[] names = (await vault.ListDirectoryAsync(folder.Length == 0 ? "/" : folder)).Where(item => !item.IsDirectory).Select(item => item.Filename).ToArray();
            CollectionAssert.AreEquivalent(new[] { name, WithMark(name) }, names);
            CollectionAssert.AreEqual(Content, await vault.ReadAllBytesAsync($"{folder}/{WithMark(name)}"));
        }

        [TestMethod]
        public async Task PrepareSiblingAsync_CryptomatorWithoutIdBackup_FindsDirectory()
        {
            using var storage = await CreateStorageAsync();
            using VaultManager vault = await CreateAsync(TestVaultFormat.Cryptomator, storage, "/");
            string stored = await CreateFileAsync(vault, storage, "/outer/inner", Names[0]);
            foreach (string backup in (await FilesAsync(storage)).Where(path => path.EndsWith("/dirid.c9r", StringComparison.Ordinal)))
            {
                await storage.DeleteAsync(backup);
            }

            string? sibling = await vault.PrepareSiblingAsync(stored, WithMark);

            Assert.IsNotNull(sibling);
            await storage.MoveAsync(stored, sibling, overwrite: false);
            CollectionAssert.AreEqual(Content, await vault.ReadAllBytesAsync("/outer/inner/" + WithMark(Names[0])));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task PrepareSiblingAsync_NoReadableFile_GivesNull(TestVaultFormat format)
        {
            using var storage = await CreateStorageAsync();
            using VaultManager vault = await CreateAsync(format, storage, "/");
            string stored = await CreateFileAsync(vault, storage, "/outer", Names[0]);
            string extension = Path.GetExtension(stored);
            string[] others =
            [
                .. (await FilesAsync(storage)).Where(path => path != stored),
                stored[..^extension.Length] + " (1)" + extension,
                "/elsewhere/" + Path.GetFileName(stored),
                "/notes.txt",
            ];

            foreach (string other in others)
            {
                Assert.IsNull(await vault.PrepareSiblingAsync(other, WithMark), other);
            }
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task PrepareSiblingAsync_StorageFails_Throws(TestVaultFormat format)
        {
            using var storage = await CreateStorageAsync();
            IStorage recorded = RecordingStorageProxy.Wrap(storage, out RecordingStorageProxy recorder);
            using VaultManager vault = await CreateAsync(format, recorded, "/");
            string stored = await CreateFileAsync(vault, storage, "/outer", Names[0]);
            recorder.BeforeCall = _ => throw new IOException("storage error");

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.PrepareSiblingAsync(stored, WithMark));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task IsStoredFileContent_EveryFileOfAVault_OnlyContentCounts(TestVaultFormat format)
        {
            using var storage = await CreateStorageAsync();
            using VaultManager vault = await CreateAsync(format, storage, "/");
            var contents = new List<string>();
            foreach (string name in Names)
            {
                contents.Add(await CreateFileAsync(vault, storage, "/outer", name));
            }
            await vault.CreateDirectoryAsync("/" + Names[2]);

            string[] found = (await FilesAsync(storage)).Where(VaultManager.IsStoredFileContent).ToArray();

            CollectionAssert.AreEquivalent(contents, found);
        }

        [TestMethod]
        [DataRow("/d/AB/CDEF/dir.uvf.0123456789abcdef0123456789abcdef.tmp")]
        [DataRow("/d/AB/CDEF/name.uvf/symlink.uvf")]
        [DataRow("/d/AB/CDEF/name.c9r/symlink.c9r")]
        [DataRow("/vault.uvf.bkup")]
        [DataRow("/masterkey.cryptomator")]
        [DataRow("/readme.txt")]
        public void IsStoredFileContent_Structure_IsFalse(string path) => Assert.IsFalse(VaultManager.IsStoredFileContent(path));

        private static string WithMark(string name) => Path.GetFileNameWithoutExtension(name) + Mark + Path.GetExtension(name);

        [TestCleanup]
        public void Cleanup() => Directory.Delete(_folder, recursive: true);

        private Task<IStorage> CreateStorageAsync() => UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_folder);

        private static Task<VaultManager> CreateAsync(TestVaultFormat format, IStorage storage, string vaultPath) => format == TestVaultFormat.Uvf
            ? VaultManager.CreateUvfVaultAsync(storage, Password.ToCharArray(), vaultPath)
            : VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), vaultPath);

        /// <summary>Creates a file in the vault; returns the one in the storage with its ciphertext.</summary>
        private static async Task<string> CreateFileAsync(VaultManager vault, IStorage storage, string folder, string name)
        {
            string path = string.Empty;
            foreach (string part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                path += "/" + part;
                if (!await vault.DirectoryExistsAsync(path)) await vault.CreateDirectoryAsync(path);
            }

            string[] before = await FilesAsync(storage);
            await vault.WriteAllBytesAsync($"{folder}/{name}", Content);
            return (await FilesAsync(storage)).Except(before)
                .Single(stored => !stored.EndsWith("/name.c9s", StringComparison.Ordinal) && !stored.EndsWith(".original.uvf", StringComparison.Ordinal));
        }

        private static async Task<string[]> FilesAsync(IStorage storage, string folder = "/")
        {
            var found = new List<string>();
            foreach (FileObject item in await storage.ReadDirAsync(folder))
            {
                string path = (folder == "/" ? "/" : folder + "/") + Path.GetFileName(item.Filename);
                if (item.IsDirectory) found.AddRange(await FilesAsync(storage, path));
                else found.Add(path);
            }

            return found.ToArray();
        }
    }
}
