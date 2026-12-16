using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>Buffers handed to a storage by address stay where they are, however often the GC runs meanwhile.</summary>
    [TestClass]
    public class PinnedStorageBufferTests
    {
        private string _directory = null!;
        private VaultManager _manager = null!;
        private RelocatingStorageProxy _relocator = null!;

        private UvfStorageDecorator Storage => (UvfStorageDecorator)_manager.EncryptingStorage;

        [TestInitialize]
        public async Task Setup()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"uvf-pinned-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
            IStorage local = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_directory);
            IStorage storage = RelocatingStorageProxy.Wrap(local, out _relocator);
            _manager = await VaultManager.CreateMultiUserUvfVaultAsync(
                storage, "pinned-pass-123".ToCharArray(), VaultManager.StorageRoot, encryptFilenames: true, kdfParams: null, ownsStorage: true);
        }

        [TestCleanup]
        public void Cleanup()
        {
            _manager.Dispose();
            Directory.Delete(_directory, recursive: true);
        }

        [TestMethod]
        public async Task CreateDirectory_BuffersMoveDuringStorageCalls_NestedContentIsReachable()
        {
            for (int i = 0; i < 5; i++)
            {
                await Storage.CreateDirectoryAsync($"/d{i}");
                await Storage.CreateDirectoryAsync($"/d{i}/inner");
                await _manager.WriteAllBytesAsync($"/d{i}/inner/file", new byte[] { 1, 2, 3 });

                Assert.AreEqual("inner", (await Storage.ReadDirAsync($"/d{i}")).Single().Filename);
                Assert.AreEqual("file", (await Storage.ReadDirAsync($"/d{i}/inner")).Single().Filename);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, await _manager.ReadAllBytesAsync($"/d{i}/inner/file"));
            }
        }

        [TestMethod]
        public async Task CreateSymlink_BuffersMoveDuringStorageCalls_TargetReadsBack()
        {
            for (int i = 0; i < 5; i++)
            {
                await Storage.CreateSymlinkAsync($"/link{i}", $"../target/{i}");
                Assert.AreEqual($"../target/{i}", await Storage.ReadSymlinkAsync($"/link{i}"));
            }
        }

        [TestMethod]
        public async Task ReadMetadata_StorageDeliversSmallParts_ReadsAllOfThem()
        {
            await Storage.CreateDirectoryAsync("/dir");
            await Storage.CreateSymlinkAsync("/link", "target");
            _relocator.MaxReadSize = 50;

            await Storage.CreateDirectoryAsync("/dir/inner");
            Assert.AreEqual("inner", (await Storage.ReadDirAsync("/dir")).Single().Filename);
            Assert.AreEqual("target", await Storage.ReadSymlinkAsync("/link"));
        }

        [TestMethod]
        public async Task ReadMetadata_StorageEndsEarly_ReportsTheShortRead()
        {
            await Storage.CreateDirectoryAsync("/dir");
            await Storage.CreateSymlinkAsync("/link", "target");
            _relocator.MaxReadSize = 50;
            _relocator.EndsAfterFirstRead = true;

            var creating = await Assert.ThrowsExceptionAsync<IOException>(() => Storage.CreateDirectoryAsync("/dir/inner"));
            var opening = await Assert.ThrowsExceptionAsync<IOException>(() => Storage.OpenAsync("/dir/file", OpenFlags.ReadOnly));
            var link = await Assert.ThrowsExceptionAsync<IOException>(() => Storage.ReadSymlinkAsync("/link"));

            foreach (IOException error in new[] { creating, opening, link })
            {
                StringAssert.Contains(error.Message, "50 of");
            }
        }
    }
}
