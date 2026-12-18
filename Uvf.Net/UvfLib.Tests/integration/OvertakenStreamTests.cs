using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.TestContent;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// The handle that creates a file writes it with the sequential stream. What it does after others have changed the file
    /// must not bring back what it knew before.
    /// </summary>
    [TestClass]
    public class OvertakenStreamTests
    {
        public static IEnumerable<object[]> Kinds => SharedVault.Kinds;

        public static IEnumerable<object[]> Formats => [[TestVaultFormat.Uvf], [TestVaultFormat.Cryptomator]];

        /// <summary>Creates the file with 10 bytes.</summary>
        private static async Task<IntPtr> CreateFileAsync(SharedVault vault)
        {
            IntPtr creator = await vault.OpenAsync();
            await vault.WriteAsync(creator, 0, Filled(10, 1));
            return creator;
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task FlushAsync_ByOvertakenCreator_OtherHandleStillWritesAtTheEnd(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr creator = await CreateFileAsync(vault);
            IntPtr a = await vault.OpenAsync();
            IntPtr c = await vault.OpenAsync();
            await vault.WriteAsync(c, 0, Filled(1, 1));
            await vault.WriteAsync(a, 10, Filled(1000, 2));

            await vault.FlushAsync(creator);

            await vault.WriteAsync(c, 1010, Filled(10, 3));
            await vault.CloseAsync(c);
            await vault.CloseAsync(a);
            await vault.CloseAsync(creator);
            AssertContent(Join(Filled(10, 1), Filled(1000, 2), Filled(10, 3)), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task FlushAsync_ByOvertakenCreator_ReaderSeesEverything(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr creator = await CreateFileAsync(vault);
            IntPtr reader = await vault.OpenAsync(OpenFlags.ReadOnly);
            await vault.ReadAsync(reader, 0, 10);
            IntPtr a = await vault.OpenAsync();
            await vault.WriteAsync(a, 10, Filled(1000, 2));

            await vault.FlushAsync(creator);

            AssertContent(Join(Filled(10, 1), Filled(1000, 2)), await vault.ReadAsync(reader, 0, 5000));
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task FlushAsync_ByOvertakenCreator_StreamStillFindsTheEnd(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr creator = await CreateFileAsync(vault);
            await using Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            a.Position = 10;
            await a.WriteAsync(Filled(1000, 2));

            await vault.FlushAsync(creator);

            Assert.AreEqual(1010L, a.Seek(0, SeekOrigin.End));
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task WriteAsync_ByCreatorAfterSetLengthOfOther_KeepsTheLength(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr creator = await CreateFileAsync(vault);
            Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            a.SetLength(1000);

            await vault.WriteAsync(creator, 10, Filled(10, 2));

            await vault.CloseAsync(creator);
            await a.DisposeAsync();
            AssertContent(Join(Filled(10, 1), Filled(10, 2), new byte[980]), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReadAsync_ByCreatorAfterSetLengthOfOther_KeepsTheLength(TestVaultFormat format, TestStorageKind kind)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, kind);
            IntPtr creator = await CreateFileAsync(vault);
            Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            a.SetLength(1000);

            AssertContent(Join(Filled(10, 1), new byte[990]), await vault.ReadAsync(creator, 0, 5000));

            await vault.CloseAsync(creator);
            await a.DisposeAsync();
            AssertContent(Join(Filled(10, 1), new byte[990]), await vault.ReadAllAsync());
        }

        [DataTestMethod]
        [DynamicData(nameof(Formats))]
        public async Task ReadAsync_ByOvertakenCreatorWhileOthersContentCannotBeSaved_KeepsThatContent(TestVaultFormat format)
        {
            await using SharedVault vault = await SharedVault.CreateAsync(format, TestStorageKind.Numbered);
            IntPtr creator = await CreateFileAsync(vault);
            IntPtr a = await vault.OpenAsync();
            await vault.WriteAsync(a, 10, Filled(1000, 2));
            FailWrites(vault);

            await vault.ReadAsync(creator, 0, 5000);

            vault.Recorder.BeforeCall = null;
            IntPtr reader = await vault.OpenAsync(OpenFlags.ReadOnly);
            AssertContent(Join(Filled(10, 1), Filled(1000, 2)), await vault.ReadAsync(reader, 0, 5000));
        }

        /// <summary>The header of a new Cryptomator file is written late, so the file is still empty.</summary>
        [TestMethod]
        public async Task OpenWriteAsync_ContentOfOtherHandleInEmptyFileCannotBeSaved_FailsAndKeepsThatContent()
        {
            await using SharedVault vault = await SharedVault.CreateAsync(TestVaultFormat.Cryptomator, TestStorageKind.Numbered);
            FailWrites(vault);
            Stream a = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true));

            vault.Recorder.BeforeCall = null;
            await a.WriteAsync(Filled(10, 1));
            Stream b = await vault.Manager.OpenWriteAsync(SharedVault.FilePath, requestRandomWrite: true);
            b.Position = 10;
            await b.WriteAsync(Filled(10, 2));
            await b.DisposeAsync();
            await a.DisposeAsync();
            AssertContent(Join(Filled(10, 1), Filled(10, 2)), await vault.ReadAllAsync());
        }

        private static void FailWrites(SharedVault vault) => vault.Recorder.BeforeCall = name =>
        {
            if (name == nameof(IStorage.WriteAsync))
            {
                throw new IOException("No space left on device");
            }
        };
    }
}
