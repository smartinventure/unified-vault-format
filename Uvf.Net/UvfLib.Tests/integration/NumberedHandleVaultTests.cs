using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// SFTP and rclone storages hand out plain numbers as file handles. A vault on such a storage has to read and
    /// write its files through the storage's handle operations, including edits in place across chunk boundaries.
    /// </summary>
    [TestClass]
    public class NumberedHandleVaultTests
    {
        private const string Password = "numbered-handles-pass-123";
        private const string FilePath = "/docs/data.bin";
        private const int InitialLength = 100_000;
        private const int ChunkBoundary = 32 * 1024;
        private const int AppendLength = 3_000;

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task WriteEditAppendReopen_OnNumberedHandleStorage_ReadsBackEveryByte(TestVaultFormat format)
        {
            var random = new Random(7);
            byte[] expected = new byte[InitialLength];
            random.NextBytes(expected);
            byte[] edit = new byte[40];
            random.NextBytes(edit);
            byte[] appended = new byte[AppendLength];
            random.NextBytes(appended);

            using var storage = new NumberedHandleStorage();
            await storage.InitializeAsync("memory://", "/");

            using (VaultManager created = await CreateAsync(format, storage))
            {
                await created.EncryptingStorage.CreateDirectoryAsync("/docs");
                await WriteAsync(created.EncryptingStorage, OpenFlags.Create | OpenFlags.ReadWrite, 0, expected);
                await WriteAsync(created.EncryptingStorage, OpenFlags.ReadWrite, ChunkBoundary - (edit.Length / 2), edit);
                await WriteAsync(created.EncryptingStorage, OpenFlags.ReadWrite, InitialLength, appended);
            }

            edit.CopyTo(expected, ChunkBoundary - (edit.Length / 2));
            byte[] all = new byte[InitialLength + AppendLength];
            expected.CopyTo(all, 0);
            appended.CopyTo(all, InitialLength);

            using VaultManager loaded = await LoadAsync(format, storage);
            CollectionAssert.AreEqual(all, await ReadAllAsync(loaded.EncryptingStorage));
        }

        private static Task<VaultManager> CreateAsync(TestVaultFormat format, IStorage storage)
        {
            return format == TestVaultFormat.Uvf
                ? VaultManager.CreateMultiUserUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)
                : VaultManager.CreateCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot);
        }

        private static Task<VaultManager> LoadAsync(TestVaultFormat format, IStorage storage)
        {
            return format == TestVaultFormat.Uvf
                ? VaultManager.LoadMultiUserUvfVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot)
                : VaultManager.LoadCryptomatorVaultAsync(storage, Password.ToCharArray(), VaultManager.StorageRoot);
        }

        private static async Task WriteAsync(IStorage storage, OpenFlags flags, long offset, byte[] data)
        {
            IntPtr handle = await storage.OpenAsync(FilePath, flags);
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, buffer, data.Length);
                await storage.WriteAsync(FilePath, handle, offset, data.Length, buffer);
                await storage.FlushToDiskAsync(FilePath, handle);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(FilePath, handle);
            }
        }

        private static async Task<byte[]> ReadAllAsync(IStorage storage)
        {
            FileObject info = await storage.GetFileInfoAsync(FilePath);
            byte[] result = new byte[info.Size];
            IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.ReadOnly);
            IntPtr buffer = Marshal.AllocHGlobal(result.Length);
            try
            {
                int total = 0;
                while (total < result.Length)
                {
                    int read = await storage.ReadAsync(FilePath, handle, total, result.Length - total, buffer + total);
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                }

                Marshal.Copy(buffer, result, 0, total);
                return result[..total];
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(FilePath, handle);
            }
        }
    }
}
