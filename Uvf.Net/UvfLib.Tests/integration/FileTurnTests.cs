using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.FileTurnScene;

namespace UvfLib.Tests.integration
{
    /// <summary>Who waits for whom when a call to the storage takes long, and what happens if it fails.</summary>
    [TestClass]
    public class FileTurnTests
    {
        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAsync_StorageHangs_OtherFilesAndDirectoriesStayUsable(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr writer = await vault.OpenAsync();
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task write = vault.WriteAsync(writer, 0, Filled(80 * Block, 1));
            await gate.Reached;

            await vault.Manager.WriteAllBytesAsync(OtherPath, [1, 2]).WaitAsync(Soon);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, await vault.Manager.ReadAllBytesAsync(OtherPath).WaitAsync(Soon));
            await vault.Storage.CreateDirectoryAsync("/d").WaitAsync(Soon);
            await vault.Storage.MoveAsync(OtherPath, "/d/moved.bin", overwrite: false).WaitAsync(Soon);
            Assert.AreEqual(2, (await vault.Storage.ReadDirAsync("/").WaitAsync(Soon)).Count());
            await vault.Storage.DeleteDirectoryAsync("/d").WaitAsync(Soon);

            gate.Open();
            await write;
            await vault.CloseAsync(writer);
            CollectionAssert.AreEqual(Filled(80 * Block, 1), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task ReadAsync_OtherHandleHangsInSameBlock_DoesNotWait(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr first = await OpenReaderAsync(vault);
            IntPtr second = await OpenReaderAsync(vault);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.ReadAsync));
            Task<byte[]> hanging = vault.ReadAsync(first, 0, 10);
            await gate.Reached;

            CollectionAssert.AreEqual(Filled(10, 9), await vault.ReadAsync(second, 0, 10).WaitAsync(Soon));

            gate.Open();
            CollectionAssert.AreEqual(Filled(10, 9), await hanging);
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task ReadAsync_WriterHangsInOtherBlocks_DoesNotWait(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr writer = await vault.OpenAsync();
            await vault.WriteAsync(writer, 2 * Block, Filled(10, 1));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task flush = vault.FlushAsync(writer);
            await gate.Reached;

            CollectionAssert.AreEqual(Filled(Block, 9), await vault.ReadAsync(reader, 0, Block).WaitAsync(Soon));

            gate.Open();
            await flush;
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task ReadAsync_WriterHangsInSameBlock_WaitsAndSeesTheWholeWrite(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr writer = await vault.OpenAsync();
            await vault.WriteAsync(writer, 0, Filled(2 * Block, 1));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task flush = vault.FlushAsync(writer);
            await gate.Reached;

            Task<byte[]> read = vault.ReadAsync(reader, Block, 10);
            await AssertWaitsAsync(read);

            gate.Open();
            CollectionAssert.AreEqual(Filled(10, 1), await read.WaitAsync(Soon));
            await flush;
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAsync_ReaderHangsInSameBlock_WaitsUntilItHasRead(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr writer = await vault.OpenAsync();
            await vault.WriteAsync(writer, 3 * Block, Filled(1, 9)); // its stream exists
            await vault.FlushAsync(writer);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.ReadAsync));
            Task<byte[]> read = vault.ReadAsync(reader, 0, 10);
            await gate.Reached;

            Task write = vault.WriteAsync(writer, 0, Filled(Block, 1));
            await AssertWaitsAsync(write);

            gate.Open();
            CollectionAssert.AreEqual(Filled(10, 9), await read);
            await write.WaitAsync(Soon);
            CollectionAssert.AreEqual(Filled(10, 1), await vault.ReadAsync(reader, 0, 10));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task OpenAsync_TwoCreatorsAtTheSameMoment_ShareOneFile(TestVaultFormat format)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, TestStorageKind.Numbered);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.OpenAsync));
            Task<Stream> first = Task.Run(() => vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true));
            await gate.Reached;
            Task<Stream> second = Task.Run(() => vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true));
            await AssertWaitsAsync(second);
            gate.Open();

            await using (Stream a = await first)
            await using (Stream b = await second)
            {
                await a.WriteAsync(Filled(20, 1));
                b.Position = 10;
                await b.WriteAsync(Filled(20, 2));
            }

            CollectionAssert.AreEqual(Filled(10, 1).Concat(Filled(20, 2)).ToArray(), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task OpenAsync_WhileTheFileIsMoved_JoinsTheMovedFile(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr a = await vault.OpenAsync();
            await vault.WriteAsync(a, 0, Filled(10, 1));
            await vault.FlushAsync(a);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.MoveAsync));
            Task move = Task.Run(() => vault.Storage.MoveAsync(SharedVault.FilePath, OtherPath, overwrite: false));
            await gate.Reached;

            Task<IntPtr> openOld = vault.OpenAsync(OpenFlags.ReadWrite);
            Task<IntPtr> openNew = vault.Storage.OpenAsync(OtherPath, OpenFlags.ReadWrite);
            await AssertWaitsAsync(Task.WhenAny(openOld, openNew));
            gate.Open();
            await move;

            await Assert.ThrowsExceptionAsync<IOException>(() => openOld.WaitAsync(Soon));
            IntPtr b = await openNew.WaitAsync(Soon);
            await vault.WriteAsync(a, 5, Filled(10, 2));
            CollectionAssert.AreEqual(Filled(5, 1).Concat(Filled(10, 2)).ToArray(), await vault.ReadAsync(b, 0, 15));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task MoveAsync_OverOpenFileFailsWithoutEffect_HandlesStillShareTheFile(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync(OtherPath, [1]);
            IntPtr a = await vault.OpenAsync();
            await vault.WriteAsync(a, 0, Filled(10, 1));
            vault.Recorder.BeforeMove = (_, _) => throw new IOException("Permission denied");
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.MoveAsync(OtherPath, SharedVault.FilePath, overwrite: true));
            vault.Recorder.BeforeMove = null;

            IntPtr b = await vault.OpenAsync();
            await vault.WriteAsync(a, 10, Filled(10, 2));
            await vault.WriteAsync(b, 20, Filled(10, 3));
            await vault.WriteAsync(a, 30, Filled(10, 4));
            byte[] expected = Filled(10, 1).Concat(Filled(10, 2)).Concat(Filled(10, 3)).Concat(Filled(10, 4)).ToArray();
            CollectionAssert.AreEqual(expected, await vault.ReadAsync(b, 0, 40));
            await vault.CloseAsync(b);
            await vault.CloseAsync(a);
            CollectionAssert.AreEqual(expected, (await vault.ReadAllAsync())[..40]);
        }
    }
}
