using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Connectors;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A vault must live entirely inside the storage it is given: creating, reopening and reading it
    /// may not touch this computer's disk. An in-memory storage stands in for SFTP, rclone or S3.
    /// </summary>
    [TestClass]
    public class StorageNeutralVaultTests
    {
        private const string Password = "storage-neutral-pass-123";
        private const string FilePath = "/notes/today.txt";
        private const string Content = "written to a storage that is not a local folder";

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf, VaultManager.StorageRoot)]
        [DataRow(TestVaultFormat.Uvf, "/vaults/photos")]
        [DataRow(TestVaultFormat.Cryptomator, VaultManager.StorageRoot)]
        [DataRow(TestVaultFormat.Cryptomator, "/vaults/photos")]
        public async Task CreateThenLoad_OnMemoryStorage_ReadsBackFileAndKeepsKeyFileInStorage(TestVaultFormat format, string vaultPath)
        {
            using var storage = new MemoryStorage();
            await storage.InitializeAsync("memory://", "/");

            using (VaultManager created = await CreateAsync(format, storage, vaultPath))
            {
                await created.EncryptingStorage.CreateDirectoryAsync("/notes");
                await WriteAllAsync(created.EncryptingStorage, FilePath, Content);
            }

            string keyFile = format == TestVaultFormat.Uvf ? VaultManager.UvfVaultFileName : VaultManager.CryptomatorMasterkeyFileName;
            string keyFilePath = vaultPath == VaultManager.StorageRoot ? "/" + keyFile : vaultPath + "/" + keyFile;
            Assert.IsTrue(await storage.FileExistsAsync(keyFilePath), $"The key file must be stored in the storage at {keyFilePath}.");

            using VaultManager loaded = await LoadAsync(format, storage, vaultPath);
            Assert.AreEqual(Content, await ReadAllAsync(loaded.EncryptingStorage, FilePath));
        }

        [TestMethod]
        public async Task LoadMultiUserUvfVaultAsync_NoVaultInStorage_ThrowsFileNotFound()
        {
            using var storage = new MemoryStorage();
            await storage.InitializeAsync("memory://", "/");

            await Assert.ThrowsExceptionAsync<FileNotFoundException>(
                () => VaultManager.LoadMultiUserUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot));
        }

        private static Task<VaultManager> CreateAsync(TestVaultFormat format, IStorage storage, string vaultPath)
        {
            return format == TestVaultFormat.Uvf
                ? VaultManager.CreateMultiUserUvfVaultAsync(storage, Password.ToCharArray(), vaultPath)
                : VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), vaultPath);
        }

        private static Task<VaultManager> LoadAsync(TestVaultFormat format, IStorage storage, string vaultPath)
        {
            return format == TestVaultFormat.Uvf
                ? VaultManager.LoadMultiUserUvfVaultAsync(storage, Password.ToCharArray(), vaultPath)
                : VaultManager.LoadCryptomatorVaultAsync(storage, Password.ToCharArray(), vaultPath);
        }

        private static async Task WriteAllAsync(IStorage storage, string path, string content)
        {
            byte[] data = Encoding.UTF8.GetBytes(content);
            IntPtr handle = await storage.OpenAsync(path, OpenFlags.Create | OpenFlags.ReadWrite);
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, buffer, data.Length);
                await storage.WriteAsync(path, handle, 0, data.Length, buffer);
                await storage.FlushAsync(path, handle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(path, handle);
            }
        }

        private static async Task<string> ReadAllAsync(IStorage storage, string path)
        {
            const int MaximumBytes = 4096;
            IntPtr handle = await storage.OpenAsync(path, OpenFlags.ReadOnly);
            IntPtr buffer = Marshal.AllocHGlobal(MaximumBytes);
            try
            {
                int read = await storage.ReadAsync(path, handle, 0, MaximumBytes, buffer);
                byte[] bytes = new byte[Math.Max(read, 0)];
                Marshal.Copy(buffer, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(path, handle);
            }
        }
    }
}
