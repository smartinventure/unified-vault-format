using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Windows does not replace a file that is open. Such a move must not change what the vault knows about the open file. On
    /// other systems the storage below the vault is made to refuse.
    /// </summary>
    [TestClass]
    public class RefusedReplacementTests
    {
        private static readonly string LongSuffix = new('n', 200);

        public static IEnumerable<object[]> Cases =>
            from TestVaultFormat format in new[] { TestVaultFormat.Uvf, TestVaultFormat.Cryptomator }
            from bool isLongName in new[] { false, true }
            from bool isSaved in new[] { false, true }
            from bool isSourceSaved in new[] { false, true }
            select new object[] { format, isLongName, isSaved, isSourceSaved };

        [TestMethod]
        [DataRow(TestVaultFormat.Uvf, false)]
        [DataRow(TestVaultFormat.Uvf, true)]
        [DataRow(TestVaultFormat.Cryptomator, false)]
        [DataRow(TestVaultFormat.Cryptomator, true)]
        public async Task Move_OverAnOpenFileIsRefused_ChangesNothing(TestVaultFormat format, bool isLongName)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            (string source, string target) = Names(isLongName);
            byte[] content = Data(2 * Block);
            await vault.Manager.WriteAllBytesAsync(source, Data(300));
            OpenVaultFile open = await OpenAsync(vault, target, isSaved: true);
            RefuseMoves(vault);

            await RefusedReplacement.AssertChangesNothingAsync(
                vault.Manager,
                vault.DirectoryPath,
                source,
                target,
                async () =>
                {
                    await open.WriteAsync(0, content);
                    await open.CloseAsync();
                    vault.Recorder.BeforePath = null;
                },
                content);
        }

        /// <summary>Two handles of one file share its content, also after a move over it was refused.</summary>
        [TestMethod]
        [DynamicData(nameof(Cases))]
        public async Task Move_OverAnOpenFileIsRefused_LaterHandlesShareTheFile(
            TestVaultFormat format, bool isLongName, bool isSaved, bool isSourceSaved)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            (string source, string target) = Names(isLongName);
            byte[] content = Data(3 * Block);
            byte[] sourceContent = Data(Block + 300);
            OpenVaultFile moved = await OpenAsync(vault, source, isSourceSaved);
            OpenVaultFile first = await OpenAsync(vault, target, isSaved);
            RefuseMoves(vault);
            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.MoveAsync(source, target, overwrite: true));

            await first.WriteAsync(0, content[..Block]);
            OpenVaultFile second = await OpenVaultFile.OpenAsync(vault.Manager, target, asStream: false);
            await second.WriteAsync(Block, content[Block..(2 * Block)]);
            await first.WriteAsync(2 * Block, content[(2 * Block)..]);
            await second.CloseAsync();
            await first.CloseAsync();
            await moved.WriteAsync(0, sourceContent);
            await moved.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(target));
            CollectionAssert.AreEqual(sourceContent, await vault.Manager.ReadAllBytesAsync(source));
        }

        /// <summary>Two files without a header look the same. The move took effect, so the open target is another file now.</summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf, false)]
        [DataRow(TestVaultFormat.Uvf, true)]
        [DataRow(TestVaultFormat.Cryptomator, false)]
        [DataRow(TestVaultFormat.Cryptomator, true)]
        public async Task Move_OfACreatedFileOverACreatedOneIsReportedAsFailed_OldHandleLeavesTheMovedFileAlone(TestVaultFormat format, bool isLongName)
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Windows does not replace an open file, so the move can't take effect.");
            }

            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            (string source, string target) = Names(isLongName);
            byte[] content = Data(2 * Block);
            OpenVaultFile moved = await OpenAsync(vault, source, isSaved: false);
            OpenVaultFile replaced = await OpenAsync(vault, target, isSaved: false);
            vault.Recorder.AfterCall = member =>
            {
                if (member == nameof(IStorage.MoveAsync))
                {
                    throw new IOException("The answer was lost.");
                }
            };
            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.MoveAsync(source, target, overwrite: true));
            vault.Recorder.AfterCall = null;

            await moved.WriteAsync(0, content);
            await moved.FlushAsync();
            await replaced.WriteAsync(0, Data(10));
            await replaced.CloseAsync();
            await moved.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(target));
        }

        /// <summary>The content of a directory does not move with it, so an open file in it does not matter.</summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Move_DirectoryWithAnOpenFile_HandleSavesIntoTheMovedOne(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            byte[] content = Data(2 * Block);
            await vault.Manager.CreateDirectoryAsync("/dir");
            await vault.Manager.CreateDirectoryAsync("/empty");
            OpenVaultFile open = await OpenAsync(vault, "/dir/file", isSaved: true);

            await vault.Manager.MoveAsync("/dir", "/empty", overwrite: true);
            await open.WriteAsync(0, content);
            await open.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync("/empty/file"));
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/dir"));
        }

        private static (string Source, string Target) Names(bool areLong)
            => areLong ? ("/g" + LongSuffix, "/f" + LongSuffix) : ("/g", "/f");

        /// <summary>A file that is not saved was only created: its handle has not written anything yet.</summary>
        private static async Task<OpenVaultFile> OpenAsync(RecordedVault vault, string path, bool isSaved)
        {
            OpenVaultFile open = await OpenVaultFile.OpenAsync(vault.Manager, path, asStream: false);
            if (isSaved)
            {
                await open.WriteAsync(0, Data(100));
                await open.FlushAsync();
            }

            return open;
        }

        private static void RefuseMoves(RecordedVault vault)
        {
            if (OperatingSystem.IsWindows())
            {
                return;
            }

            vault.Recorder.BeforePath = (member, _) =>
            {
                if (member == nameof(IStorage.MoveAsync))
                {
                    throw new UnauthorizedAccessException("Access to the path is denied.");
                }
            };
        }
    }
}
