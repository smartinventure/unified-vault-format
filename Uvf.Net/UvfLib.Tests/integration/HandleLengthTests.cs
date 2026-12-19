using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The length of a file is changed through the handle API of a vault, which is how a filesystem driver on top of
    /// <see cref="IStorage"/> does it: Windows overwrites a file by truncating the open handle and reserving space.
    /// </summary>
    [TestClass]
    public class HandleLengthTests
    {
        private const string FilePath = "/data.bin";
        private const int UvfBlock = 32_740;
        private const int CryptomatorBlock = 32_768;
        private const int OriginalLength = 200_000;
        private const int KeepSize = 1;
        private const int PunchHole = 2;

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator, 0)]
        [DataRow(TestVaultFormat.Cryptomator, 5)]
        [DataRow(TestVaultFormat.Cryptomator, CryptomatorBlock - 1)]
        [DataRow(TestVaultFormat.Cryptomator, CryptomatorBlock)]
        [DataRow(TestVaultFormat.Cryptomator, 2 * CryptomatorBlock + 1)]
        [DataRow(TestVaultFormat.Cryptomator, OriginalLength)]
        [DataRow(TestVaultFormat.Cryptomator, OriginalLength + 70_000)]
        [DataRow(TestVaultFormat.Uvf, 0)]
        [DataRow(TestVaultFormat.Uvf, 5)]
        [DataRow(TestVaultFormat.Uvf, UvfBlock - 1)]
        [DataRow(TestVaultFormat.Uvf, UvfBlock)]
        [DataRow(TestVaultFormat.Uvf, 2 * UvfBlock + 1)]
        [DataRow(TestVaultFormat.Uvf, OriginalLength)]
        [DataRow(TestVaultFormat.Uvf, OriginalLength + 70_000)]
        public async Task TruncateAsync_OpenHandle_KeepsThePrefixAndFillsWithZeros(TestVaultFormat format, int newLength)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);

            await file.SetLengthAsync(newLength);

            byte[] expected = Resized(original, newLength);
            CollectionAssert.AreEqual(expected, await vault.Manager.ReadAllBytesAsync(FilePath), "while open");
            await file.CloseAsync();
            CollectionAssert.AreEqual(expected, await vault.Manager.ReadAllBytesAsync(FilePath), "after closing");
            Assert.AreEqual(newLength, (await vault.Manager.EncryptingStorage.GetFileInfoAsync(FilePath)).Size);
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_ZeroThenWrite_ReplacesTheContent(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(FilePath, CreateContent(OriginalLength));
            byte[] replacement = CreateContent(90_000)[100..];
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);

            await file.SetLengthAsync(0);
            await file.WriteAsync(0, replacement);
            await file.CloseAsync();

            CollectionAssert.AreEqual(replacement, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_UnsavedWritesPastTheNewEnd_DropsThem(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);

            await file.WriteAsync(150_000, [1, 2, 3]);
            await file.SetLengthAsync(40_000);
            await file.CloseAsync();

            CollectionAssert.AreEqual(original[..40_000], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_NewFile_HasTheLengthInZeros(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream: false);

            await file.SetLengthAsync(50_000);
            await file.CloseAsync();

            CollectionAssert.AreEqual(new byte[50_000], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_NoHandle_ChangesTheFileAtThePath(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await vault.Manager.EncryptingStorage.TruncateAsync(FilePath, IntPtr.Zero, 45_000);

            CollectionAssert.AreEqual(original[..45_000], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_NoHandleAndMissingFile_FailsAndCreatesNothing(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;

            await Assert.ThrowsExceptionAsync<IOException>(() => storage.TruncateAsync(FilePath, IntPtr.Zero, 0));

            Assert.IsFalse(await storage.FileExistsAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task TruncateAsync_InvalidArguments_AreRefused(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            IStorage storage = vault.Manager.EncryptingStorage;

            await Assert.ThrowsExceptionAsync<ArgumentOutOfRangeException>(() => storage.TruncateAsync(FilePath, IntPtr.Zero, -1));
            await Assert.ThrowsExceptionAsync<ArgumentException>(() => storage.TruncateAsync(FilePath, new IntPtr(12345), 0));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator, KeepSize, 1_000)]
        [DataRow(TestVaultFormat.Cryptomator, 0, 70_000)]
        [DataRow(TestVaultFormat.Uvf, KeepSize, 1_000)]
        [DataRow(TestVaultFormat.Uvf, 0, 70_000)]
        public async Task FAllocateAsync_PastTheEnd_ExtendsOnlyWithoutKeepSize(TestVaultFormat format, int mode, int expectedLength)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(1_000);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await AllocateAsync(vault, mode, offset: 60_000, length: 10_000);

            CollectionAssert.AreEqual(Resized(original, expectedLength), await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task FAllocateAsync_InsideTheFile_NeverShortensIt(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await AllocateAsync(vault, mode: 0, offset: 0, length: 10);

            CollectionAssert.AreEqual(original, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task FAllocateAsync_PunchHole_IsRefusedAndChangesNothing(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await Assert.ThrowsExceptionAsync<NotSupportedException>(
                () => AllocateAsync(vault, KeepSize | PunchHole, offset: 0, length: 1_000));

            CollectionAssert.AreEqual(original, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        private static async Task AllocateAsync(RecordedVault vault, int mode, long offset, long length)
        {
            IStorage storage = vault.Manager.EncryptingStorage;
            IntPtr handle = await storage.OpenAsync(FilePath, OpenFlags.ReadWrite);
            try
            {
                await storage.FAllocateAsync(FilePath, handle, mode, offset, length);
            }
            finally
            {
                await storage.CloseAsync(FilePath, handle);
            }
        }

        private static byte[] Resized(byte[] content, int length)
        {
            byte[] resized = (byte[])content.Clone();
            Array.Resize(ref resized, length);
            return resized;
        }

        private static byte[] CreateContent(int length)
        {
            byte[] content = new byte[length];
            new Random(42).NextBytes(content);
            return content;
        }
    }
}
