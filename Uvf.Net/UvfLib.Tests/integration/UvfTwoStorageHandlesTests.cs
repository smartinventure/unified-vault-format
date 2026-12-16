using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>Two handles of the storage API on one UVF file, over storages with and without direct stream access.</summary>
    [TestClass]
    public class UvfTwoStorageHandlesTests
    {
        private const string FilePath = "/f.bin";

        private string _directory = null!;

        [TestInitialize]
        public void Setup()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"uvf-two-handles-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
        }

        [TestCleanup]
        public void Cleanup() => Directory.Delete(_directory, recursive: true);

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Close_CreatorOnlyRead_KeepsWhatTheOtherHandleWrote(bool numberedHandles)
        {
            using VaultManager manager = await CreateVaultAsync(numberedHandles);
            IStorage vault = manager.EncryptingStorage;
            byte[] content = RandomBytes(100_000);

            IntPtr creator = await vault.OpenAsync(FilePath, OpenFlags.ReadWrite | OpenFlags.Create);
            await ReadAsync(vault, creator, new byte[10]);
            await WriteWithOtherHandleAsync(vault, content);
            await vault.CloseAsync(FilePath, creator);

            CollectionAssert.AreEqual(content, await manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Write_CreatorWritesAfterTheOtherHandle_ChangesOnlyItsBytes(bool numberedHandles)
        {
            using VaultManager manager = await CreateVaultAsync(numberedHandles);
            IStorage vault = manager.EncryptingStorage;
            byte[] content = RandomBytes(100_000);

            IntPtr creator = await vault.OpenAsync(FilePath, OpenFlags.ReadWrite | OpenFlags.Create);
            await WriteWithOtherHandleAsync(vault, content);
            await WriteAsync(vault, creator, new byte[10]);
            await vault.CloseAsync(FilePath, creator);

            Array.Clear(content, 0, 10);
            CollectionAssert.AreEqual(content, await manager.ReadAllBytesAsync(FilePath));
        }

        [TestMethod]
        public async Task OpenRead_StorageKnowsTheNewLengthLater_AsksForItAgain()
        {
            const int LastBlockRead = 2; // after the header; the short length is known by then
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = RandomBytes(100_000);
            HashSet<string> before = vault.PhysicalFiles().ToHashSet();
            await vault.Manager.WriteAllBytesAsync(FilePath, content);
            string physicalPath = vault.PhysicalFiles().Single(file => !before.Contains(file));
            byte[] complete = File.ReadAllBytes(physicalPath);
            using (FileStream file = File.OpenWrite(physicalPath))
            {
                file.SetLength(50_000);
            }

            int reads = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.ReadAsync) && ++reads == LastBlockRead)
                {
                    using var file = new FileStream(physicalPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    file.Write(complete);
                }
            };

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        /// <summary>A vault on local files. Through the proxy, it has to use the storage's handle operations.</summary>
        private async Task<VaultManager> CreateVaultAsync(bool numberedHandles)
        {
            IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_directory);
            if (numberedHandles)
            {
                storage = RecordingStorageProxy.Wrap(storage, out _);
            }

            return await VaultManager.CreateMultiUserUvfVaultAsync(
                storage, "two-handles-pass-1".ToCharArray(), VaultManager.StorageRoot, encryptFilenames: true, kdfParams: null, ownsStorage: true);
        }

        private static async Task WriteWithOtherHandleAsync(IStorage vault, byte[] content)
        {
            IntPtr other = await vault.OpenAsync(FilePath, OpenFlags.ReadWrite);
            await WriteAsync(vault, other, content);
            await vault.CloseAsync(FilePath, other);
        }

        private static Task WriteAsync(IStorage vault, IntPtr handle, byte[] data) =>
            WithPinnedAsync(data, address => vault.WriteAsync(FilePath, handle, 0, data.Length, address));

        private static Task ReadAsync(IStorage vault, IntPtr handle, byte[] data) =>
            WithPinnedAsync(data, address => vault.ReadAsync(FilePath, handle, 0, data.Length, address));

        private static async Task WithPinnedAsync(byte[] data, Func<IntPtr, Task> action)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await action(pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
            }
        }

        private static byte[] RandomBytes(int length)
        {
            byte[] data = new byte[length];
            new Random(length).NextBytes(data);
            return data;
        }
    }
}
