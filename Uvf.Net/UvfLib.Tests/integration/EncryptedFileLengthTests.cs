using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// SetLength on a random-write stream truncates or extends the cleartext, as on a plain file, and the file reads
    /// back with exactly the kept bytes. This is what a filesystem adapter does for O_TRUNC and ftruncate.
    /// </summary>
    [TestClass]
    public class EncryptedFileLengthTests
    {
        private const string FilePath = "/data.bin";
        private const int ChunkSize = 32 * 1024;
        private const int OriginalLength = 200_000;

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator, 0L)]
        [DataRow(TestVaultFormat.Cryptomator, 5L)]
        [DataRow(TestVaultFormat.Cryptomator, ChunkSize - 1L)]
        [DataRow(TestVaultFormat.Cryptomator, ChunkSize * 1L)]
        [DataRow(TestVaultFormat.Cryptomator, 100_000L)]
        [DataRow(TestVaultFormat.Uvf, 0L)]
        [DataRow(TestVaultFormat.Uvf, 5L)]
        [DataRow(TestVaultFormat.Uvf, ChunkSize * 1L)]
        [DataRow(TestVaultFormat.Uvf, 100_000L)]
        public async Task SetLength_Shorter_KeepsOnlyThePrefix(TestVaultFormat format, long newLength)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(newLength);
                Assert.AreEqual(newLength, stream.Length);
            }

            CollectionAssert.AreEqual(original[..(int)newLength], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_ZeroThenWrite_ReplacesTheContent(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(FilePath, CreateContent(OriginalLength));
            byte[] replacement = { 0x58, 0x59 };

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(0);
                stream.Position = 0;
                await stream.WriteAsync(replacement);
            }

            CollectionAssert.AreEqual(replacement, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_ShorterWithUnflushedWritesPastTheEnd_DropsThem(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(OriginalLength);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.Position = 150_000;
                await stream.WriteAsync(new byte[] { 1, 2, 3 });
                stream.SetLength(40_000);
            }

            CollectionAssert.AreEqual(original[..40_000], await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_Longer_AppendsZeros(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(1_000);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);
            const int newLength = 70_000;

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(newLength);
            }

            byte[] expected = new byte[newLength];
            original.CopyTo(expected, 0);
            CollectionAssert.AreEqual(expected, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_ThenEditAndReopen_StaysReadable(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] expected = CreateContent(OriginalLength)[..90_000];
            await vault.Manager.WriteAllBytesAsync(FilePath, CreateContent(OriginalLength));

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(expected.Length);
            }

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                Assert.AreEqual(expected.Length, stream.Length);
                stream.Position = 89_998;
                await stream.WriteAsync(new byte[] { 7, 7, 7, 7 });
            }

            byte[] grown = new byte[90_002];
            expected.CopyTo(grown, 0);
            new byte[] { 7, 7, 7, 7 }.CopyTo(grown, 89_998);
            CollectionAssert.AreEqual(grown, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_LongerThenWriteInOrder_WritesEachByteOnce(TestVaultFormat format)
        {
            // Windows copies size the target first, then fill it in order. Larger than the stream's chunk
            // cache (16 x 32 KiB), or eager zeros would be overwritten in memory and never reach the storage.
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] content = CreateContent(2 * 1024 * 1024);
            await vault.Manager.WriteAllBytesAsync(FilePath, Array.Empty<byte>());
            vault.Recorder.ClearCalls();

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(content.Length);
                Assert.AreEqual(content.Length, stream.Length);
                await stream.WriteAsync(content);
            }

            long written = vault.Recorder.BytesWritten;
            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(FilePath));
            Assert.IsTrue(written < content.Length * 1.2, $"wrote {written} bytes for {content.Length} of content");
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_Longer_ReadsZerosBeforeClose(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            byte[] original = CreateContent(1_000);
            await vault.Manager.WriteAllBytesAsync(FilePath, original);

            await using var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true);
            stream.SetLength(50_000);
            stream.Position = 0;
            byte[] read = new byte[50_000];
            int total = 0;
            int n;
            while (total < read.Length && (n = await stream.ReadAsync(read.AsMemory(total))) > 0)
            {
                total += n;
            }

            byte[] expected = new byte[50_000];
            original.CopyTo(expected, 0);
            Assert.AreEqual(expected.Length, total);
            CollectionAssert.AreEqual(expected, read);
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task SetLength_LongerThenWriteFarAhead_FillsTheHoleWithZeros(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(FilePath, Array.Empty<byte>());
            byte[] tail = { 9, 9, 9 };

            await using (var stream = await vault.Manager.OpenWriteAsync(FilePath, requestRandomWrite: true))
            {
                stream.SetLength(100_000);
                stream.Position = 70_000;
                await stream.WriteAsync(tail);
            }

            byte[] expected = new byte[100_000];
            tail.CopyTo(expected, 70_000);
            CollectionAssert.AreEqual(expected, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        private static byte[] CreateContent(int length)
        {
            byte[] content = new byte[length];
            new Random(42).NextBytes(content);
            return content;
        }
    }
}
