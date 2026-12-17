using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.TestContent;

namespace UvfLib.Tests.integration
{
    /// <summary>Several handles of one vault write the same file.</summary>
    [TestClass]
    public class SharedWriteTests
    {
        private const int Block = 32740;

        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_OtherHandleHasUnflushedDataInBlock_KeepsBoth(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(1000, 0));
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync();

            await vault.WriteAsync(a, 0, Filled(100, 1));
            await vault.WriteAsync(b, 200, Filled(100, 2));
            await vault.WriteAsync(a, 400, Filled(100, 3));
            await vault.CloseAsync(b);
            await vault.CloseAsync(a);

            AssertContent(
                Join(Filled(100, 1), Filled(100, 0), Filled(100, 2), Filled(100, 0), Filled(100, 3), Filled(500, 0)),
                await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_SameBytesByTwoHandles_LastCallWins(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(1000, 0));
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync();

            await vault.WriteAsync(a, 100, Filled(200, 1));
            await vault.WriteAsync(b, 200, Filled(200, 2));
            await vault.CloseAsync(b);
            await vault.CloseAsync(a);

            AssertContent(Join(Filled(100, 0), Filled(100, 1), Filled(200, 2), Filled(600, 0)), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_OtherHandleMadeCachedBlockLonger_KeepsFileReadable(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(1000, 0));
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync();
            await vault.WriteAsync(a, 500, Filled(10, 1));
            await vault.FlushAsync(a); // the block stays in the cache

            await vault.WriteAsync(b, 1000, Filled(2000, 2));
            await vault.FlushAsync(b);
            await vault.WriteAsync(a, 0, Filled(10, 3));
            await vault.CloseAsync(a);
            await vault.CloseAsync(b);

            AssertContent(
                Join(Filled(10, 3), Filled(490, 0), Filled(10, 1), Filled(490, 0), Filled(2000, 2)),
                await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_PastKnownEndAfterOtherHandlesAppend_KeepsAppendedData(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(100, 0));
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync();
            await vault.WriteAsync(a, 0, Filled(1, 1));
            await vault.FlushAsync(a);

            await vault.WriteAsync(b, 100, Filled(2 * Block, 2));
            await vault.FlushAsync(b);
            await vault.WriteAsync(a, (2 * Block) + 200, Filled(10, 3));
            await vault.CloseAsync(a);
            await vault.CloseAsync(b);

            AssertContent(
                Join(Filled(1, 1), Filled(99, 0), Filled(2 * Block, 2), Filled(100, 0), Filled(10, 3)),
                await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_AppendFlagAfterOtherHandlesAppend_WritesAtCurrentEnd(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(100, 0));
            const OpenFlags Append = OpenFlags.WriteOnly | OpenFlags.Create | OpenFlags.Append;
            IntPtr a = await vault.OpenAsync(Append);
            IntPtr b = await vault.OpenAsync(Append);

            await vault.WriteAsync(a, 0, Filled(10, 1));
            await vault.WriteAsync(b, 0, Filled(10, 2));
            await vault.WriteAsync(a, 0, Filled(10, 3));
            await vault.CloseAsync(a);
            await vault.CloseAsync(b);

            AssertContent(Join(Filled(100, 0), Filled(10, 1), Filled(10, 2), Filled(10, 3)), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_PastEndAfterOtherHandleShrankFile_FillsGapWithZeros(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(3 * Block, 9));
            IntPtr a = await vault.OpenAsync();
            await vault.WriteAsync(a, 0, Filled(1, 1));
            await vault.FlushAsync(a);

            await using (Stream b = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true))
            {
                b.SetLength(10);
                await b.FlushAsync();
                await vault.WriteAsync(a, (2 * Block) + 5, Filled(10, 3));
                await vault.CloseAsync(a);
            }

            AssertContent(Join(Filled(1, 1), Filled(9, 9), new byte[(2 * Block) - 5], Filled(10, 3)), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetLength_UpWhileOtherHandleWritesThere_KeepsWrittenData(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(10, 9));
            Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            IntPtr b = await vault.OpenAsync();

            a.SetLength(2 * Block);
            await vault.WriteAsync(b, Block, Filled(100, 2));
            await vault.CloseAsync(b);
            await a.DisposeAsync();

            AssertContent(
                Join(Filled(10, 9), new byte[Block - 10], Filled(100, 2), new byte[Block - 100]),
                await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task SetLength_Up_OtherHandlesReadZerosAtOnce(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(10, 9));
            IntPtr b = await vault.OpenAsync(OpenFlags.ReadOnly);
            AssertContent(Filled(10, 9), await vault.ReadAsync(b, 0, 100));

            await using Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            a.SetLength(Block + 10);

            AssertContent(Join(Filled(10, 9), new byte[Block]), await vault.ReadAsync(b, 0, 3 * Block));
            await vault.CloseAsync(b);
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_NotFlushed_IsSeenByOtherHandles(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr a = await vault.OpenAsync();
            IntPtr b = await vault.OpenAsync(OpenFlags.ReadOnly);

            await vault.WriteAsync(a, 0, Filled(100, 1));
            AssertContent(Filled(100, 1), await vault.ReadAsync(b, 0, 1000));
            await vault.WriteAsync(a, 100, Filled(Block, 2));
            AssertContent(Join(Filled(100, 1), Filled(Block, 2)), await vault.ReadAsync(b, 0, 2 * Block));
            await vault.WriteAsync(a, 50, Filled(10, 3));
            AssertContent(Filled(10, 3), await vault.ReadAsync(b, 50, 10));

            await vault.CloseAsync(a);
            await vault.CloseAsync(b);
            AssertContent(
                Join(Filled(50, 1), Filled(10, 3), Filled(40, 1), Filled(Block, 2)), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReadAsync_BlockCachedBeforeOtherHandleWrote_SeesNewContent(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(1000, 9));
            IntPtr reader = await vault.OpenAsync(OpenFlags.ReadOnly);
            IntPtr writer = await vault.OpenAsync();
            AssertContent(Filled(1000, 9), await vault.ReadAsync(reader, 0, 2000));

            await vault.WriteAsync(writer, 0, Filled(1500, 1));
            await vault.FlushAsync(writer);

            AssertContent(Filled(1500, 1), await vault.ReadAsync(reader, 0, 2000));
            await vault.CloseAsync(reader);
            await vault.CloseAsync(writer);
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_TwoHandlesInParallelInSameBlocks_KeepsAllBytes(TestVaultFormat format, TestStorageKind kind)
        {
            const int Calls = 60;
            const int Size = 1500;
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, []);

            async Task WriteEverySecondAsync(int first)
            {
                IntPtr handle = await vault.OpenAsync();
                for (int i = first; i < Calls; i += 2)
                {
                    await vault.WriteAsync(handle, i * Size, Filled(Size, (byte)(i + 1)));
                }

                await vault.CloseAsync(handle);
            }

            await Task.WhenAll(Task.Run(() => WriteEverySecondAsync(0)), Task.Run(() => WriteEverySecondAsync(1)));

            byte[] expected = Join(Enumerable.Range(0, Calls).Select(i => Filled(Size, (byte)(i + 1))).ToArray());
            AssertContent(expected, await vault.ReadAllAsync());
        }
    }
}
