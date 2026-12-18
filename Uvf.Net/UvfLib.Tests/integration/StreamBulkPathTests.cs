using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Large files through the stream paths the native ABI uses (random-write stream, decrypting stream), sized so
    /// the batched, parallel chunk encryption and the whole-chunk bulk reads are exercised: several cache flushes on
    /// write, multi-chunk reads that start on and off chunk boundaries, a short last chunk, holes, patches, and
    /// tampering detected inside a bulk read.
    /// </summary>
    [TestClass]
    public class StreamBulkPathTests
    {
        private const int Chunk = 32 * 1024;
        private const int MiB = 1024 * 1024;
        private const int Size = 5 * MiB + 123; // > two 2 MiB write batches, short last chunk

        [DataTestMethod, DataRow(false), DataRow(true)]
        public Task LargeWrite_ReadsBackWithEveryReadSize(bool cryptomator) => WithVault(cryptomator, async vm =>
        {
            byte[] data = RandomBytes(Size);
            await WriteInPieces(vm, "/big.bin", data, MiB);

            foreach (int readSize in new[] { MiB, 3 * Chunk, Chunk, 7000 })
            {
                CollectionAssert.AreEqual(data, await ReadInPieces(vm, "/big.bin", readSize), $"read size {readSize}");
            }
        });

        [DataTestMethod, DataRow(false), DataRow(true)]
        public Task UnalignedStart_ThenBulkRead_MatchesSource(bool cryptomator) => WithVault(cryptomator, async vm =>
        {
            byte[] data = RandomBytes(Size);
            await WriteInPieces(vm, "/big.bin", data, 128 * 1024);

            await using Stream rs = await vm.OpenReadAsync("/big.bin");
            var head = new byte[Chunk + 5];
            Assert.AreEqual(head.Length, ReadFully(rs, head));
            var rest = new byte[Size - head.Length];
            Assert.AreEqual(rest.Length, ReadFully(rs, rest));
            CollectionAssert.AreEqual(data, head.Concat(rest).ToArray());

            rs.Seek(2 * Chunk, SeekOrigin.Begin); // back onto a boundary: bulk path again
            var mid = new byte[4 * Chunk];
            Assert.AreEqual(mid.Length, ReadFully(rs, mid));
            CollectionAssert.AreEqual(data.Skip(2 * Chunk).Take(mid.Length).ToArray(), mid);
        });

        [DataTestMethod, DataRow(false), DataRow(true)]
        public Task PatchAcrossBatches_InNewSession_KeepsTheRest(bool cryptomator) => WithVault(cryptomator, async vm =>
        {
            byte[] data = RandomBytes(Size);
            await WriteInPieces(vm, "/big.bin", data, MiB);

            byte[] patch = RandomBytes(3 * MiB);
            const int at = MiB + 777; // unaligned, spans more than one cache flush
            await using (Stream ws = await vm.OpenWriteAsync("/big.bin", requestRandomWrite: true))
            {
                ws.Seek(at, SeekOrigin.Begin);
                ws.Write(patch, 0, patch.Length);
            }
            patch.CopyTo(data, at);

            CollectionAssert.AreEqual(data, await ReadInPieces(vm, "/big.bin", MiB));
        });

        [DataTestMethod, DataRow(false), DataRow(true)]
        public Task WriteFarPastTheEnd_LeavesZeros(bool cryptomator) => WithVault(cryptomator, async vm =>
        {
            byte[] tail = RandomBytes(100_000);
            const int at = 3 * MiB + 11;
            await using (Stream ws = await vm.OpenWriteAsync("/sparse.bin", requestRandomWrite: true))
            {
                ws.Seek(at, SeekOrigin.Begin);
                ws.Write(tail, 0, tail.Length);
            }

            byte[] back = await ReadInPieces(vm, "/sparse.bin", MiB);
            Assert.AreEqual(at + tail.Length, back.Length);
            Assert.IsTrue(back.Take(at).All(b => b == 0), "the gap must read back as zeros");
            CollectionAssert.AreEqual(tail, back.Skip(at).ToArray());
        });

        [DataTestMethod, DataRow(false), DataRow(true)]
        public Task TamperedChunk_FailsTheBulkRead(bool cryptomator) => WithVault(cryptomator, async (vm, dir) =>
        {
            await WriteInPieces(vm, "/big.bin", RandomBytes(Size), MiB);

            // The biggest file under the vault directory is the ciphertext of /big.bin.
            string physical = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .OrderByDescending(f => new FileInfo(f).Length).First();
            const long chunk10 = 68 + 10L * (Chunk + 28) + 100;
            using (var fs = new FileStream(physical, FileMode.Open, FileAccess.ReadWrite))
            {
                fs.Position = chunk10;
                int b = fs.ReadByte();
                fs.Position = chunk10;
                fs.WriteByte((byte)(b ^ 0x01));
            }

            await using Stream rs = await vm.OpenReadAsync("/big.bin");
            var buffer = new byte[MiB]; // chunks 0..31 in one bulk read, chunk 10 among them
            var damaged = Assert.ThrowsException<DamagedFileException>(() => ReadFully(rs, buffer));
            if (cryptomator)
                Assert.IsInstanceOfType<AuthenticationTagMismatchException>(damaged.InnerException);
            else
                Assert.IsInstanceOfType<AuthenticationFailedException>(damaged.InnerException);
        });

        // --- helpers ---

        private static async Task WithVault(bool cryptomator, Func<VaultManager, Task> body)
        {
            await WithVault(cryptomator, (vm, _) => body(vm));
        }

        private static async Task WithVault(bool cryptomator, Func<VaultManager, string, Task> body)
        {
            string dir = Path.Combine(Path.GetTempPath(), $"uvf-bulk-{(cryptomator ? "c" : "u")}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            try
            {
                char[] pw = "bulk-pass-123".ToCharArray();
                using VaultManager vm = cryptomator
                    ? await VaultManager.CreateCryptomatorVaultAsync(dir, pw)
                    : await VaultManager.CreateUvfVaultAsync(dir, pw);
                await body(vm, dir);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        private static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            RandomNumberGenerator.Fill(b);
            return b;
        }

        private static async Task WriteInPieces(VaultManager vm, string path, byte[] data, int piece)
        {
            await using Stream ws = await vm.OpenWriteAsync(path, requestRandomWrite: true);
            for (int p = 0; p < data.Length; p += piece)
            {
                ws.Write(data.AsSpan(p, Math.Min(piece, data.Length - p)));
            }
        }

        private static async Task<byte[]> ReadInPieces(VaultManager vm, string path, int piece)
        {
            await using Stream rs = await vm.OpenReadAsync(path);
            using var ms = new MemoryStream();
            var buffer = new byte[piece];
            int n;
            while ((n = rs.Read(buffer, 0, buffer.Length)) > 0) ms.Write(buffer, 0, n);
            return ms.ToArray();
        }

        private static int ReadFully(Stream s, byte[] buffer)
        {
            int total = 0, n;
            while (total < buffer.Length && (n = s.Read(buffer, total, buffer.Length - total)) > 0) total += n;
            return total;
        }
    }
}
