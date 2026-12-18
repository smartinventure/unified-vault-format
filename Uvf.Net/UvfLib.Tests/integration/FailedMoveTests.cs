using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A move or delete of an open file reports an error, whether or not it took effect. Handles share the length of a
    /// file only if it is still the same file.
    /// </summary>
    [TestClass]
    public class FailedMoveTests
    {
        private const string SourcePath = "/src";
        private const string DestinationPath = "/dst";
        private const string LostReply = "The reply was lost.";

        private readonly byte[] _content = Data(5 * Block);
        private readonly byte[] _newContent = Data(100);

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Move_TookEffectButThrew_NewFileAtTheOldPathIsAnotherFile(bool lookupFails)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile file = await CreateAndOpenAsync(vault, SourcePath);
            LoseReply(vault, nameof(IStorage.MoveAsync), lookupFails, null);

            IOException error = await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.MoveAsync(SourcePath, DestinationPath, true));
            Assert.AreEqual(LostReply, error.Message);
            StopFailing(vault);

            await AssertIsAnotherFileAsync(vault, file, SourcePath);
            CollectionAssert.AreEqual(_content, await vault.Manager.ReadAllBytesAsync(DestinationPath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Move_TookEffectButThrew_NewHandlesOfTheMovedFileShareItsLength(bool isCancelled)
        {
            using var cancellation = new CancellationTokenSource();
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile file = await CreateAndOpenAsync(vault, SourcePath);
            LoseReply(vault, nameof(IStorage.MoveAsync), lookupFails: false, isCancelled ? cancellation : null);

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.MoveAsync(SourcePath, DestinationPath, true, cancellation.Token));
            StopFailing(vault);

            await AssertSharesLengthAsync(vault, file, DestinationPath);
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Delete_TookEffectButThrew_NewFileIsAnotherFile(bool lookupFails)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile file = await CreateAndOpenAsync(vault, SourcePath);
            LoseReply(vault, nameof(IStorage.DeleteAsync), lookupFails, null);

            IOException error = await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.DeleteAsync(SourcePath));
            Assert.AreEqual(LostReply, error.InnerException?.Message);
            StopFailing(vault);

            await AssertIsAnotherFileAsync(vault, file, SourcePath);
        }

        [TestMethod]
        public async Task Delete_FolderOfALongNameIsGoneButThrew_NewFileIsAnotherFile()
        {
            string path = "/" + new string('n', 200);
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Cryptomator);
            await using Stream deleted = await vault.Manager.OpenWriteAsync(path);
            deleted.Write(_content);
            LoseReply(vault, nameof(IStorage.DeleteDirectoryAsync), lookupFails: false, null);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.EncryptingStorage.DeleteAsync(path));
            StopFailing(vault);
            await vault.Manager.WriteAllBytesAsync(path, _newContent);

            CollectionAssert.AreEqual(_newContent, await vault.Manager.ReadAllBytesAsync(path));
        }

        [TestMethod]
        public async Task Move_DestinationIsDeletedThenRenameFails_NewFileAtTheDestinationIsAnotherFile()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile replaced = await CreateAndOpenAsync(vault, DestinationPath);
            string physicalPath = vault.PhysicalFiles().OrderByDescending(path => new FileInfo(path).Length).First();
            await vault.Manager.WriteAllBytesAsync(SourcePath, _newContent);
            FailBefore(vault, nameof(IStorage.MoveAsync), () => File.Delete(physicalPath));

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.EncryptingStorage.MoveAsync(SourcePath, DestinationPath, true));
            StopFailing(vault);
            OpenVaultFile created = await OpenVaultFile.OpenAsync(vault.Manager, DestinationPath, asStream: false);
            await created.WriteAsync(0, _content[..Block]);
            await created.CloseAsync();
            await replaced.CloseAsync();

            CollectionAssert.AreEqual(_content[..Block], await vault.Manager.ReadAllBytesAsync(DestinationPath));
            CollectionAssert.AreEqual(_newContent, await vault.Manager.ReadAllBytesAsync(SourcePath));
        }

        [DataTestMethod]
        [DataRow(nameof(IStorage.MoveAsync))]
        [DataRow(nameof(IStorage.DeleteAsync))]
        public async Task MoveOrDelete_ThrewWithoutEffect_HandlesStillShareTheLength(string operation)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            OpenVaultFile file = await CreateAndOpenAsync(vault, SourcePath);
            FailBefore(vault, operation, () => { });

            IStorage storage = vault.Manager.EncryptingStorage;
            await Assert.ThrowsExceptionAsync<IOException>(() => operation == nameof(IStorage.MoveAsync)
                ? storage.MoveAsync(SourcePath, DestinationPath, true)
                : storage.DeleteAsync(SourcePath));
            StopFailing(vault);

            await AssertSharesLengthAsync(vault, file, SourcePath);
        }

        /// <summary>A file of five blocks that a handle has open and has written to.</summary>
        private async Task<OpenVaultFile> CreateAndOpenAsync(RecordedVault vault, string path)
        {
            await vault.Manager.WriteAllBytesAsync(path, _content);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, path, asStream: false);
            await file.WriteAsync(4 * Block + 5, _content[(4 * Block + 5)..(4 * Block + 15)]);
            await file.FlushAsync();
            return file;
        }

        private async Task AssertIsAnotherFileAsync(RecordedVault vault, OpenVaultFile oldFile, string newPath)
        {
            await vault.Manager.WriteAllBytesAsync(newPath, _newContent);
            vault.Recorder.ClearCalls();
            await oldFile.WriteAsync(0, _content[..Block]);
            await oldFile.FlushAsync();
            CollectionAssert.DoesNotContain(vault.Recorder.Calls, nameof(IStorage.GetFileInfoAsync));

            CollectionAssert.AreEqual(_newContent, await vault.Manager.ReadAllBytesAsync(newPath));
            await oldFile.CloseAsync();
            CollectionAssert.AreEqual(_newContent, await vault.Manager.ReadAllBytesAsync(newPath));
        }

        /// <summary>Writing a full block needs the EOF block only if the handle knows that the other one cut the file.</summary>
        private async Task AssertSharesLengthAsync(RecordedVault vault, OpenVaultFile file, string path)
        {
            await using (Stream other = await vault.Manager.OpenWriteAsync(path, requestRandomWrite: true))
            {
                other.SetLength(100);
            }

            await file.WriteAsync(0, _content[..Block]);
            await file.CloseAsync();

            CollectionAssert.AreEqual(_content[..Block], await vault.Manager.ReadAllBytesAsync(path));
        }

        private static void LoseReply(RecordedVault vault, string operation, bool lookupFails, CancellationTokenSource? cancellation) =>
            vault.Recorder.AfterCall = name =>
            {
                if (name != operation)
                {
                    return;
                }

                cancellation?.Cancel();
                if (lookupFails)
                {
                    vault.Recorder.BeforeCall = _ => throw new IOException("There is no connection.");
                }

                throw new IOException(LostReply);
            };

        private static void FailBefore(RecordedVault vault, string operation, Action sideEffect) => vault.Recorder.BeforeCall = name =>
        {
            if (name == operation)
            {
                sideEffect();
                throw new IOException("The operation failed.");
            }
        };

        private static void StopFailing(RecordedVault vault)
        {
            vault.Recorder.BeforeCall = null;
            vault.Recorder.AfterCall = null;
        }
    }
}
