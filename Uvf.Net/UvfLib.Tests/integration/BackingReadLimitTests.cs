using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A read that the storage below never answers fails that one file in time, and a storage that ends a file before its
    /// length is an error, not a short file (an rclone mount whose server lost the file does both, 2026-12-26).
    /// </summary>
    [TestClass]
    public class BackingReadLimitTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(400);
        private const int FileSize = 200_000; // several chunks

        private string _directory = null!;
        private VaultManager _manager = null!;
        private StallingStorageProxy _proxy = null!;

        [TestInitialize]
        public async Task Setup()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"uvf-readlimit-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
            IStorage local = await StorageFactory.CreateInitializedLocalStorageAsync(_directory);
            IStorage storage = StallingStorageProxy.Wrap(local, out _proxy);
            _manager = await VaultManager.CreateUvfVaultAsync(
                storage, "readlimit-pass-123".ToCharArray(), VaultManager.StorageRoot, ownsStorage: true);
        }

        [TestCleanup]
        public void Cleanup()
        {
            _proxy.Release();
            _manager.Dispose();
            Directory.Delete(_directory, recursive: true);
        }

        private static byte[] Content(byte seed) => Enumerable.Range(0, FileSize).Select(i => (byte)(i * 7 + seed)).ToArray();

        /// <summary>Writes the file and returns the path of its encrypted file in the storage.</summary>
        private async Task<string> WriteAsync(string path, byte[] content)
        {
            await _manager.WriteAllBytesAsync(path, content);
            CollectionAssert.AreEqual(content, await _manager.ReadAllBytesAsync(path));
            return _proxy.LastReadPath ?? throw new AssertFailedException("no read reached the storage");
        }

        [TestMethod]
        public async Task Read_StorageNeverAnswers_FailsThatFileInTimeAndOthersGoOn()
        {
            string stuck = await WriteAsync("/stuck", Content(1));
            byte[] other = Content(2);
            await WriteAsync("/other", other);
            _manager.SetBackingReadTimeout(Limit);
            _proxy.StallPathPart = stuck;

            var clock = Stopwatch.StartNew();
            var error = await Assert.ThrowsExceptionAsync<IOException>(() => _manager.ReadAllBytesAsync("/stuck"));
            Assert.IsTrue(clock.Elapsed < Limit * 10, $"took {clock.Elapsed}");
            StringAssert.Contains(error.ToString(), "in time");

            CollectionAssert.AreEqual(other, await _manager.ReadAllBytesAsync("/other"), "other files are not held up");

            clock.Restart();
            await Assert.ThrowsExceptionAsync<IOException>(() => _manager.ReadAllBytesAsync("/stuck"));
            Assert.IsTrue(clock.Elapsed < Limit, $"a stalled file fails at once, took {clock.Elapsed}");
            Assert.IsTrue(_proxy.Hanging >= 1, "the storage is still stuck in the first read");
        }

        /// <summary>
        /// Linux lets an open of the file wait, without an end, for the page the stuck read holds: the storage must not even
        /// be asked (the box froze this way on 2026-12-27, when a file was opened for writing after its read had failed).
        /// </summary>
        [DataTestMethod]
        [DataRow(OpenFlags.ReadOnly)]
        [DataRow(OpenFlags.ReadWrite)]
        [DataRow(OpenFlags.WriteOnly | OpenFlags.Create | OpenFlags.Truncate)]
        public async Task Open_AfterAStalledRead_IsRefusedWithoutAskingTheStorage(OpenFlags flags)
        {
            string stuck = await WriteAsync("/stuck", Content(1));
            await WriteAsync("/other", Content(2));
            _manager.SetBackingReadTimeout(Limit);
            _proxy.StallPathPart = stuck;
            await Assert.ThrowsExceptionAsync<IOException>(() => _manager.ReadAllBytesAsync("/stuck"));
            _proxy.Opened.Clear();

            var error = await Assert.ThrowsExceptionAsync<IOException>(async () => await (await _manager.OpenAsync("/stuck", flags)).DisposeAsync());

            StringAssert.Contains(error.ToString(), "did not return in time");
            CollectionAssert.DoesNotContain(_proxy.Opened.ToArray(), stuck);
            await (await _manager.OpenAsync("/other", flags)).DisposeAsync();
        }

        [TestMethod]
        public async Task Read_StorageAnswersLate_TheLateDataGoesNowhere()
        {
            string stuck = await WriteAsync("/late", Content(3));
            _manager.SetBackingReadTimeout(Limit);
            _proxy.StallPathPart = stuck;
            await Assert.ThrowsExceptionAsync<IOException>(() => _manager.ReadAllBytesAsync("/late"));

            _proxy.StallPathPart = null;
            _proxy.Release(); // the stuck read now writes into its own buffer, long after the caller left
            await Task.Delay(200);
            byte[] other = Content(4);
            await _manager.WriteAllBytesAsync("/after", other);
            CollectionAssert.AreEqual(other, await _manager.ReadAllBytesAsync("/after"));
        }

        [TestMethod]
        public async Task Read_StorageEndsBeforeTheLength_IsAnError()
        {
            string cut = await WriteAsync("/cut", Content(5));
            _proxy.EndEarlyPathPart = cut;

            var error = await Assert.ThrowsExceptionAsync<IOException>(() => _manager.ReadAllBytesAsync("/cut"));
            StringAssert.Contains(error.ToString(), "ends before its length");
        }

        [TestMethod]
        public async Task Read_WithALimit_DeliversTheSameBytes()
        {
            byte[] content = Content(6);
            await _manager.WriteAllBytesAsync("/plain", content);
            _manager.SetBackingReadTimeout(TimeSpan.FromSeconds(30));
            CollectionAssert.AreEqual(content, await _manager.ReadAllBytesAsync("/plain"));
            _manager.SetBackingReadTimeout(null);
            CollectionAssert.AreEqual(content, await _manager.ReadAllBytesAsync("/plain"));
        }
    }
}
