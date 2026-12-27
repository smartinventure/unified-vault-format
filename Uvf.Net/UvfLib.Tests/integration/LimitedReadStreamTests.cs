using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The read limit for a vault in a local folder, which is how a network mount reaches the vault (the BunkerBox hands an
    /// rclone mount over as a local folder; a test with a proxy storage took another path and missed it, 2026-12-27).
    /// </summary>
    [TestClass]
    public class LimitedReadStreamTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);
        private const int FileSize = 200_000;

        private string _directory = null!;

        [TestInitialize]
        public void Setup()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"uvf-limited-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
        }

        [TestCleanup]
        public void Cleanup() => Directory.Delete(_directory, recursive: true);

        private static byte[] Content(byte seed) => Enumerable.Range(0, FileSize).Select(i => (byte)(i * 11 + seed)).ToArray();

        [TestMethod]
        public void Read_HandleNeverAnswers_FailsInTimeAndThenAtOnce()
        {
            string path = Path.Combine(_directory, "f");
            File.WriteAllBytes(path, Content(1));
            using var released = new ManualResetEventSlim(false);
            var limit = new BackingReadLimit { Timeout = Limit };
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 0);
            using var stream = new LimitedReadStream(file, "/f", limit, (handle, buffer, count, offset) =>
            {
                released.Wait();
                return 0;
            });

            var clock = Stopwatch.StartNew();
            var error = Assert.ThrowsException<IOException>(() => stream.Read(new byte[4096], 0, 4096));
            Assert.IsTrue(clock.Elapsed < Limit * 10, $"took {clock.Elapsed}");
            StringAssert.Contains(error.Message, "in time");
            Assert.IsTrue(limit.IsStalled("/f"));

            clock.Restart();
            Assert.ThrowsException<IOException>(() => stream.Read(new byte[16], 0, 16));
            Assert.IsTrue(clock.Elapsed < Limit, $"a stalled file fails at once, took {clock.Elapsed}");
            released.Set();
        }

        [TestMethod]
        public async Task Vault_InALocalFolderWithALimit_ReadsAndWritesTheSameBytes()
        {
            using VaultManager manager = await NewVaultAsync();
            manager.SetBackingReadTimeout(TimeSpan.FromSeconds(30));
            byte[] content = Content(2);
            await manager.WriteAllBytesAsync("/a", content);
            CollectionAssert.AreEqual(content, await manager.ReadAllBytesAsync("/a"));
            byte[] changed = Content(3);
            await manager.WriteAllBytesAsync("/a", changed);
            CollectionAssert.AreEqual(changed, await manager.ReadAllBytesAsync("/a"));
        }

        [TestMethod]
        public async Task Vault_InALocalFolderWithALimit_AFileCutBehindItsBackIsAnError()
        {
            using VaultManager manager = await NewVaultAsync();
            manager.SetBackingReadTimeout(TimeSpan.FromSeconds(30));
            await manager.WriteAllBytesAsync("/cut", Content(4));
            string encrypted = Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories)
                .OrderByDescending(f => new FileInfo(f).Length).First();

            using Stream reading = await manager.OpenReadAsync("/cut");
            using (var cut = new FileStream(encrypted, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                cut.SetLength(cut.Length / 2);
            }

            var buffer = new byte[FileSize];
            int total = 0;
            try
            {
                while (total < buffer.Length)
                {
                    int read = await reading.ReadAsync(buffer.AsMemory(total));
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                }
            }
            catch (IOException)
            {
                return; // the storage's short read, or the library's damaged-file check (a subclass)
            }
            catch (Exception error) when (error.GetType().Name == "DamagedFileException")
            {
                return;
            }

            Assert.Fail($"a file cut in half read as {total} bytes without an error");
        }

        private async Task<VaultManager> NewVaultAsync()
        {
            IStorage local = await StorageFactory.CreateInitializedLocalStorageAsync(_directory);
            return await VaultManager.CreateUvfVaultAsync(
                local, "limited-pass-123".ToCharArray(), VaultManager.StorageRoot, ownsStorage: true);
        }
    }
}
