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
    /// <summary>What the other handles see when a call to the storage fails.</summary>
    [TestClass]
    public class FileTurnErrorTests
    {
        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        [TestMethod]
        public async Task ReadAsync_WhileAFailedWriteIsUndone_SeesTheOldContent()
        {
            await using SharedVault vault = await CreateAsync(TestVaultFormat.Uvf);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr writer = await vault.OpenAsync();
            await vault.WriteAsync(writer, (4 * Block) - 5, Filled(100, 1));
            using var undoing = new SemaphoreSlim(0);
            using var mayUndo = new SemaphoreSlim(0);
            int writes = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.WriteAsync) && Interlocked.Increment(ref writes) == 1)
                {
                    throw new IOException("No space left on device");
                }

                if (writes == 1 && name is nameof(IStorage.TruncateAsync))
                {
                    undoing.Release();
                    mayUndo.Wait(Soon);
                }
            };

            Task flush = vault.FlushAsync(writer);
            await undoing.WaitAsync(Soon);
            Task<byte[]> other = vault.ReadAsync(reader, 0, 10);
            CollectionAssert.AreEqual(Filled(10, 9), await other.WaitAsync(Soon));
            Task<byte[]> same = vault.ReadAsync(reader, (4 * Block) - 10, 100);
            await AssertWaitsAsync(same);
            mayUndo.Release(10);

            await Assert.ThrowsExceptionAsync<IOException>(() => flush);
            byte[] expected = Filled(5, 9).Concat(Filled(95, 1)).ToArray(); // the read lets the writer try again
            CollectionAssert.AreEqual(expected, await same.WaitAsync(Soon));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAsync_ContentOfOtherHandleCannotBeSaved_FailsAndChangesNothing(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync();
            IntPtr reader = await OpenReaderAsync(vault);
            await vault.WriteAsync(a, 0, Filled(10, 1));
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.WriteAsync))
                {
                    throw new IOException("No space left on device");
                }
            };

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.WriteAsync(b, 5, Filled(10, 2)));
            CollectionAssert.AreEqual(Filled(20, 9), await vault.ReadAsync(reader, 0, 20));
            CollectionAssert.AreEqual(Filled(10, 1).Concat(Filled(10, 9)).ToArray(), await vault.ReadAsync(a, 0, 20));

            vault.Recorder.BeforeCall = null;
            CollectionAssert.AreEqual(Filled(10, 1).Concat(Filled(10, 9)).ToArray(), await vault.ReadAsync(reader, 0, 20));
            await vault.WriteAsync(b, 5, Filled(10, 2));
            CollectionAssert.AreEqual(Filled(5, 1).Concat(Filled(10, 2)).ToArray(), await vault.ReadAsync(a, 0, 15));
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task WriteAsync_StorageCallsBackIntoTheSameFile_CallbackFailsInsteadOfHanging(TestVaultFormat format)
        {
            await using SharedVault vault = await CreateAsync(format);
            IntPtr reader = await OpenReaderAsync(vault);
            IntPtr writer = await vault.OpenAsync();
            Exception? error = null;
            byte[]? elsewhere = null;
            await vault.WriteAsync(writer, 0, Filled(10, 1));
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.WriteAsync))
                {
                    vault.Recorder.BeforeCall = null;
                    elsewhere = vault.ReadAsync(reader, 2 * Block, 10).GetAwaiter().GetResult();
                    error = Assert.ThrowsException<InvalidOperationException>(() => vault.ReadAsync(reader, 0, 10).GetAwaiter().GetResult());
                }
            };

            await vault.FlushAsync(writer).WaitAsync(Soon);

            Assert.IsNotNull(error);
            CollectionAssert.AreEqual(Filled(10, 9), elsewhere);
            CollectionAssert.AreEqual(Filled(10, 1), await vault.ReadAsync(reader, 0, 10));
        }
    }
}
