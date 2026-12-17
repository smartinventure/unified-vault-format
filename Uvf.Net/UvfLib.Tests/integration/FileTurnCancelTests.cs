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
    /// <summary>Cancelling and closing while somebody else has the turn.</summary>
    [TestClass]
    public class FileTurnCancelTests
    {
        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAsync_CancelledWhileItWaits_ChangesNothing(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr first = await vault.OpenAsync();
            IntPtr second = await vault.OpenAsync();
            await vault.WriteAsync(first, 0, Filled(10, 1));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task flush = vault.FlushAsync(first);
            await gate.Reached;
            using var cancellation = new CancellationTokenSource();
            Task write = vault.WriteAsync(second, 5, Filled(10, 2), cancellation.Token);
            Task<byte[]> read = vault.ReadAsync(reader, 0, 10, cancellation.Token);
            Task<IntPtr> open = vault.OpenAsync(token: cancellation.Token);
            await AssertWaitsAsync(Task.WhenAny(write, read, open));

            await cancellation.CancelAsync();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => ExpectCancelledAsync(write));
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => ExpectCancelledAsync(read));
            await Assert.ThrowsExceptionAsync<IOException>(() => open); // opening wraps every error

            gate.Open();
            await flush;
            CollectionAssert.AreEqual(Filled(10, 1).Concat(Filled(10, 9)).ToArray(), await vault.ReadAsync(reader, 0, 20));
            await vault.WriteAsync(second, 5, Filled(10, 3));
            CollectionAssert.AreEqual(Filled(5, 1).Concat(Filled(10, 3)).ToArray(), await vault.ReadAsync(reader, 0, 15));
        }

        private static async Task ExpectCancelledAsync(Task task)
        {
            try
            {
                await task.WaitAsync(Soon);
            }
            catch (TaskCanceledException ex)
            {
                throw new OperationCanceledException(ex.Message, ex);
            }
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task CloseAsync_CancelledWhileItWaits_HandleStaysUsable(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr first = await vault.OpenAsync();
            IntPtr second = await vault.OpenAsync();
            await vault.WriteAsync(first, 0, Filled(10, 1));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task flush = vault.FlushAsync(first);
            await gate.Reached;
            using var cancellation = new CancellationTokenSource();
            Task close = vault.Storage.CloseAsync(SharedVault.FilePath, second, cancellation.Token);
            await AssertWaitsAsync(close);

            await cancellation.CancelAsync();
            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => ExpectCancelledAsync(close));

            gate.Open();
            await flush;
            CollectionAssert.AreEqual(Filled(10, 1), await vault.ReadAsync(second, 0, 10));
            await vault.CloseAsync(second);
            await vault.CloseAsync(first);
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task CloseAsync_WriteOfTheHandleIsRunning_WaitsForIt(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr writer = await vault.OpenAsync();
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task write = vault.WriteAsync(writer, 0, Filled(80 * Block, 1));
            await gate.Reached;

            Task close = vault.CloseAsync(writer);
            await AssertWaitsAsync(close);

            gate.Open();
            await write;
            await close.WaitAsync(Soon);
            CollectionAssert.AreEqual(Filled(80 * Block, 1), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task CloseAllHandlesAsync_OneFileHangs_OthersAreWrittenMeanwhile(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr hanging = await vault.OpenAsync();
            IntPtr other = await vault.Storage.OpenAsync(OtherPath, OpenFlags.ReadWrite | OpenFlags.Create);
            await vault.WriteAsync(other, 0, Filled(10, 5));
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task write = vault.WriteAsync(hanging, 0, Filled(80 * Block, 1));
            await gate.Reached;

            Task close = Task.Run(() => vault.Storage.CloseAllHandlesAsync());
            await AssertWaitsAsync(close);
            CollectionAssert.AreEqual(Filled(10, 5), await vault.Manager.ReadAllBytesAsync(OtherPath).WaitAsync(Soon));

            gate.Open();
            await write;
            await close.WaitAsync(Soon);
        }
    }
}
