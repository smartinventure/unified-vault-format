using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Writes into an existing encrypted file through the handle API must re-encrypt only the chunks they touch,
    /// under the file's existing header, so the rest of the file stays readable.
    /// </summary>
    [TestClass]
    public class EncryptedFileEditTests
    {
        private const string FilePath = "/data.bin";
        private const int OriginalLength = 200_000;
        private const int ChunkSize = 32 * 1024;
        private static readonly byte[] Change = { 0x58, 0x59, 0x5A };

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator, 0L)]
        [DataRow(TestVaultFormat.Cryptomator, 100_000L)]
        [DataRow(TestVaultFormat.Cryptomator, ChunkSize - 1L)]
        [DataRow(TestVaultFormat.Uvf, 0L)]
        [DataRow(TestVaultFormat.Uvf, 100_000L)]
        [DataRow(TestVaultFormat.Uvf, ChunkSize - 1L)]
        public async Task WriteAsync_WriteOnlyIntoExistingFile_KeepsTheRestReadable(TestVaultFormat format, long offset)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            byte[] expected = await CreateOriginalAsync(storage);

            await WriteOnceAsync(storage, OpenFlags.WriteOnly, offset, Change);

            Change.CopyTo(expected, offset);
            CollectionAssert.AreEqual(expected, await ReadAllAsync(storage));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task WriteAsync_ReadWriteHandle_ReadsItsOwnChangesAndTheOldContent(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            byte[] expected = await CreateOriginalAsync(storage);
            const long offset = 70_000;

            IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.ReadWrite);
            try
            {
                byte[] before = await ReadAsync(storage, handle, offset, Change.Length);
                CollectionAssert.AreEqual(expected[(int)offset..(int)(offset + Change.Length)], before);

                await WriteAsync(storage, handle, offset, Change);
                Change.CopyTo(expected, offset);

                CollectionAssert.AreEqual(Change, await ReadAsync(storage, handle, offset, Change.Length));
                CollectionAssert.AreEqual(expected[..1000], await ReadAsync(storage, handle, 0, 1000));
            }
            finally
            {
                await storage.CloseAsync(FilePath, handle);
            }

            CollectionAssert.AreEqual(expected, await ReadAllAsync(storage));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task WriteAsync_AppendHandle_AddsToTheEnd(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            byte[] original = await CreateOriginalAsync(storage);

            await WriteOnceAsync(storage, OpenFlags.WriteOnly | OpenFlags.Append, 0, Change);

            byte[] expected = new byte[original.Length + Change.Length];
            original.CopyTo(expected, 0);
            Change.CopyTo(expected, original.Length);
            CollectionAssert.AreEqual(expected, await ReadAllAsync(storage));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task WriteAsync_PastTheEnd_FillsTheGapWithZeros(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            byte[] original = await CreateOriginalAsync(storage);
            const long offset = OriginalLength + (3 * ChunkSize) + 5;

            await WriteOnceAsync(storage, OpenFlags.WriteOnly, offset, Change);

            byte[] expected = new byte[offset + Change.Length];
            original.CopyTo(expected, 0);
            Change.CopyTo(expected, offset);
            CollectionAssert.AreEqual(expected, await ReadAllAsync(storage));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task WriteAsync_NewFileThenEarlierOffset_ReadsBackBothWrites(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;
            byte[] expected = CreateContent();

            IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate);
            try
            {
                await WriteAsync(storage, handle, 0, expected);
                await WriteAsync(storage, handle, 10, Change);
            }
            finally
            {
                await storage.CloseAsync(FilePath, handle);
            }

            Change.CopyTo(expected, 10);
            CollectionAssert.AreEqual(expected, await ReadAllAsync(storage));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task WriteAllBytesAsync_ExistingLongerFile_ReplacesTheContent(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateOriginalAsync(vault.Manager.EncryptingStorage);

            await vault.Manager.WriteAllBytesAsync(FilePath, Change);

            CollectionAssert.AreEqual(Change, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task AppendAllTextAsync_ExistingFile_KeepsTheOldText(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllTextAsync(FilePath, "first line\n");

            await vault.Manager.AppendAllTextAsync(FilePath, "second line\n");

            Assert.AreEqual("first line\nsecond line\n", await vault.Manager.ReadAllTextAsync(FilePath));
        }

        private static byte[] CreateContent()
        {
            byte[] content = new byte[OriginalLength];
            new Random(7).NextBytes(content);
            return content;
        }

        private static async Task<byte[]> CreateOriginalAsync(IStorage storage)
        {
            byte[] content = CreateContent();
            await WriteOnceAsync(storage, OpenFlags.Create | OpenFlags.WriteOnly | OpenFlags.Truncate, 0, content);
            return content;
        }

        private static async Task WriteOnceAsync(IStorage storage, OpenFlags flags, long offset, byte[] data)
        {
            IntPtr handle = await storage.OpenAsync(FilePath, flags);
            try
            {
                await WriteAsync(storage, handle, offset, data);
            }
            finally
            {
                await storage.CloseAsync(FilePath, handle);
            }
        }

        private static async Task WriteAsync(IStorage storage, IntPtr handle, long offset, byte[] data)
        {
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            try
            {
                Marshal.Copy(data, 0, buffer, data.Length);
                await storage.WriteAsync(FilePath, handle, offset, data.Length, buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static async Task<byte[]> ReadAsync(IStorage storage, IntPtr handle, long offset, int count)
        {
            IntPtr buffer = Marshal.AllocHGlobal(count);
            try
            {
                int read = await storage.ReadAsync(FilePath, handle, offset, count, buffer);
                byte[] data = new byte[read];
                Marshal.Copy(buffer, data, 0, read);
                return data;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static async Task<byte[]> ReadAllAsync(IStorage storage)
        {
            const int capacity = 2 * 1024 * 1024;
            IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.ReadOnly);
            IntPtr buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                int total = 0;
                while (true)
                {
                    int read = await storage.ReadAsync(FilePath, handle, total, capacity - total, IntPtr.Add(buffer, total));
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                }

                byte[] data = new byte[total];
                Marshal.Copy(buffer, data, 0, total);
                return data;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                await storage.CloseAsync(FilePath, handle);
            }
        }
    }
}
