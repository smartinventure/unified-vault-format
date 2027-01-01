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
    /// What works on the encrypted files below a vault can keep what leads to a file, and put it back when somebody else
    /// deleted the directory or the name in the meantime.
    /// </summary>
    [TestClass]
    public class StoredFilePlaceTests
    {
        private const string Password = "stored-place-pass-123";
        private static readonly string LongName = new('n', 200);
        private static readonly byte[] Content = [1, 2, 3, 4, 5];
        private readonly string _folder = Directory.CreateTempSubdirectory("uvf-place-").FullName;

        public static IEnumerable<object[]> Cases =>
            from format in Enum.GetValues<TestVaultFormat>()
            from vaultPath in new[] { "/", "/vaults/photos" }
            from path in new[] { "/Brief.txt", $"/{LongName}.txt", "/outer/inner/Brief.txt", $"/outer/{LongName}/{LongName}.txt" }
            select new object[] { format, vaultPath, path };

        [TestMethod]
        [DynamicData(nameof(Cases))]
        public async Task FindStoredFileAsync_FileAndDirectoriesDeleted_AllOfItCanBePutBack(TestVaultFormat format, string vaultPath, string path)
        {
            using IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_folder);
            using VaultManager vault = await CreateAsync(format, storage, vaultPath);
            await WriteAsync(vault, path);

            StoredFilePlace place = await vault.FindStoredFileAsync(path);

            Dictionary<string, byte[]> kept = await KeepAsync(storage, place);
            await DeleteAllAsync(vault, path);
            Assert.IsFalse(await storage.FileExistsAsync(place.StoredPath));
            foreach ((string file, byte[] content) in kept)
            {
                await StorageDirectory.CreateWithParentsAsync(storage, StoragePaths.DirectoryOf(file)!, default);
                await StorageFileContent.WriteAsync(storage, file, content);
            }

            CollectionAssert.AreEqual(Content, await vault.ReadAllBytesAsync(path));
            string parent = path[..path.LastIndexOf('/')];
            Assert.AreEqual(Path.GetFileName(path), (await vault.ListDirectoryAsync(parent.Length == 0 ? "/" : parent)).Single().Filename);
            Assert.AreEqual(path.Count(character => character == '/') - 1, place.Folders.Count);
        }

        [TestMethod]
        [DynamicData(nameof(Cases))]
        public async Task SurroundingsOf_StoredFile_AgreesWithItsPlaceAndIsThere(TestVaultFormat format, string vaultPath, string path)
        {
            using IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_folder);
            using VaultManager vault = await CreateAsync(format, storage, vaultPath);
            await WriteAsync(vault, path);
            StoredFilePlace place = await vault.FindStoredFileAsync(path);

            StoredFileSurroundings surroundings = VaultManager.SurroundingsOf(place.StoredPath)!;

            Assert.AreEqual(place.NameFile, surroundings.NameFile);
            bool isCryptomatorRoot = format == TestVaultFormat.Cryptomator && place.Folders.Count == 0;
            Assert.AreEqual(!isCryptomatorRoot, await storage.FileExistsAsync(surroundings.BackupFile), surroundings.BackupFile);
            if (place.Folders.Count > 0)
            {
                Assert.AreEqual(place.Folders[^1].ContentPath, surroundings.ContentPath);
                Assert.AreEqual(place.Folders[^1].BackupFile, surroundings.BackupFile);
            }
        }

        [TestMethod]
        [DataRow("/vault.uvf")]
        [DataRow("/d/AA/BBBB/dir.uvf")]
        [DataRow("/d/AA/BBBB/dirid.c9r")]
        [DataRow("/Brief.txt")]
        public void SurroundingsOf_NoFileContent_IsNull(string storedPath) => Assert.IsNull(VaultManager.SurroundingsOf(storedPath));

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf, "inner")]
        [DataRow(TestVaultFormat.Cryptomator, "inner")]
        [DataRow(TestVaultFormat.Uvf, null)]
        [DataRow(TestVaultFormat.Cryptomator, null)]
        public async Task PrepareSiblingDirectoryAsync_NameTakenByAnother_OldOneIsReachableUnderTheNewName(TestVaultFormat format, string? shortName)
        {
            string name = shortName ?? LongName;
            string path = $"/outer/{name}/Brief.txt";
            using IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_folder);
            using VaultManager vault = await CreateAsync(format, storage, "/");
            await WriteAsync(vault, path);
            StoredFolderPlace folder = (await vault.FindStoredFileAsync(path)).Folders[^1];

            string? sibling = await vault.PrepareSiblingDirectoryAsync(folder.DirectoryFile, old => old + " (old)");

            Assert.IsNotNull(sibling);
            await StorageDirectory.CreateWithParentsAsync(storage, StoragePaths.DirectoryOf(sibling)!, default);
            await storage.MoveAsync(folder.DirectoryFile, sibling, overwrite: false);
            CollectionAssert.AreEqual(Content, await vault.ReadAllBytesAsync($"/outer/{name} (old)/Brief.txt"));
            Assert.IsTrue((await vault.ListDirectoryAsync("/outer")).Any(item => item.Filename == name + " (old)"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task FindStoredFileAsync_NoDirectory_Throws(TestVaultFormat format)
        {
            using IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_folder);
            using VaultManager vault = await CreateAsync(format, storage, "/");

            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.FindStoredFileAsync("/missing/Brief.txt"));
            await Assert.ThrowsExceptionAsync<ArgumentException>(() => vault.FindStoredFileAsync("/"));
        }

        [TestCleanup]
        public void Cleanup() => Directory.Delete(_folder, recursive: true);

        private static Task<VaultManager> CreateAsync(TestVaultFormat format, IStorage storage, string vaultPath) => format == TestVaultFormat.Uvf
            ? VaultManager.CreateUvfVaultAsync(storage, Password.ToCharArray(), vaultPath)
            : VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), vaultPath);

        private static async Task WriteAsync(VaultManager vault, string path)
        {
            for (int end = path.IndexOf('/', 1); end > 0; end = path.IndexOf('/', end + 1))
            {
                await vault.CreateDirectoryAsync(path[..end]);
            }

            await vault.WriteAllBytesAsync(path, Content);
        }

        /// <summary>The content of everything that leads to the file, from the top, and of the file itself.</summary>
        private static async Task<Dictionary<string, byte[]>> KeepAsync(IStorage storage, StoredFilePlace place)
        {
            IEnumerable<string?> files = place.Folders
                .SelectMany(folder => new[] { folder.BackupFile, folder.NameFile, folder.DirectoryFile })
                .Concat([place.NameFile, place.StoredPath]);
            var kept = new Dictionary<string, byte[]>();
            foreach (string file in files.OfType<string>())
            {
                kept[file] = await StorageFileContent.ReadAsync(storage, file);
            }

            return kept;
        }

        private static Task DeleteAllAsync(VaultManager vault, string path)
        {
            int end = path.IndexOf('/', 1);
            return end < 0 ? vault.EncryptingStorage.DeleteAsync(path) : vault.EncryptingStorage.DeleteDirectoryAsync(path[..end]);
        }
    }
}
