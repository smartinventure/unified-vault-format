using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A UVF file is moved, replaced or deleted while it is open for writing, on a storage that knows lengths only by
    /// path. What is written afterwards belongs to the opened file, wherever it is now.
    /// </summary>
    [TestClass]
    public class OpenFileMoveTests
    {
        private const string FilePath = "/f";
        private const string MovedPath = "/g";

        [DataTestMethod]
        [DataRow(false, 1)]
        [DataRow(true, 1)]
        [DataRow(false, 70)]
        [DataRow(true, 70)]
        public async Task Write_AfterMove_IsStoredInTheMovedFile(bool asStream, int blocks)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(blocks * Block);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await file.WriteAsync(0, content[..50]);

            await vault.Manager.EncryptingStorage.MoveAsync(FilePath, MovedPath, overwrite: true);
            await file.WriteAsync(0, content);
            await file.FlushAsync();
            await file.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(MovedPath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Close_MovedAndALargerFileIsAtTheOldPath_BothFilesAreComplete(bool asStream)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(Block);
            byte[] newContent = Data(200_000);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await file.WriteAsync(0, content);

            await vault.Manager.EncryptingStorage.MoveAsync(FilePath, MovedPath, overwrite: true);
            await vault.Manager.WriteAllBytesAsync(FilePath, newContent);
            await file.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(MovedPath));
            CollectionAssert.AreEqual(newContent, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Write_CreatedFileIsMovedBeforeTheFirstWrite_IsStoredInTheMovedFile(bool asStream)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(Block);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);

            await vault.Manager.EncryptingStorage.MoveAsync(FilePath, MovedPath, overwrite: false);
            await file.WriteAsync(0, content);
            await file.CloseAsync();

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(MovedPath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Write_AnotherFileIsMovedOverTheOpenOne_LeavesThatFileAlone(bool asStream)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] newContent = Data(5 * Block);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            await vault.Manager.WriteAllBytesAsync(MovedPath, newContent[..100]);
            OpenVaultFile replaced = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            OpenVaultFile moved = await OpenVaultFile.OpenAsync(vault.Manager, MovedPath, asStream);
            await replaced.WriteAsync(0, Data(10));
            await moved.WriteAsync(0, newContent[..Block]);
            if (OperatingSystem.IsWindows())
            {
                // Windows does not replace an open file. Both handles must go on with their own files.
                await moved.FlushAsync();
                await RefusedReplacement.AssertChangesNothingAsync(
                    vault.Manager,
                    vault.DirectoryPath,
                    MovedPath,
                    FilePath,
                    async () =>
                    {
                        await replaced.WriteAsync(0, Data(2 * Block));
                        await replaced.CloseAsync();
                    },
                    Data(2 * Block));
                await moved.WriteAsync(Block, newContent[Block..]);
                await moved.CloseAsync();
                CollectionAssert.AreEqual(newContent, await vault.Manager.ReadAllBytesAsync(FilePath));
                return;
            }

            await vault.Manager.EncryptingStorage.MoveAsync(MovedPath, FilePath, overwrite: true);
            await replaced.WriteAsync(0, Data(2 * Block));
            await replaced.FlushAsync();
            await moved.WriteAsync(Block, newContent[Block..]);
            await moved.CloseAsync();
            await replaced.CloseAsync();

            CollectionAssert.AreEqual(newContent, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task Write_FileIsDeleted_WorksAndLeavesANewFileAlone(bool asStream, bool isWrittenBefore)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] newContent = Data(5 * Block);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            OpenVaultFile deleted = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            if (isWrittenBefore)
            {
                await deleted.WriteAsync(0, Data(10));
            }

            await vault.Manager.EncryptingStorage.DeleteAsync(FilePath);
            await deleted.WriteAsync(0, Data(Block));
            await deleted.FlushAsync();
            OpenVaultFile created = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);
            await created.WriteAsync(0, newContent[..Block]);
            await deleted.WriteAsync(0, Data(2 * Block));
            await deleted.CloseAsync();
            await created.WriteAsync(Block, newContent[Block..]);
            await created.CloseAsync();

            CollectionAssert.AreEqual(newContent, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Write_FolderIsDeleted_Works(bool asStream)
        {
            const string Folder = "/folder";
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.EncryptingStorage.CreateDirectoryAsync(Folder);
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, Folder + FilePath, asStream);

            await vault.Manager.EncryptingStorage.DeleteDirectoryAsync(Folder);
            await file.WriteAsync(0, Data(2 * Block));
            await file.FlushAsync();
            await file.CloseAsync();

            Assert.IsFalse(await vault.Manager.EncryptingStorage.DirectoryExistsAsync(Folder));
        }

        [DataTestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Write_FileInfoFails_DoesNotNeedIt(bool asStream)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            byte[] content = Data(2 * Block);
            await vault.Manager.WriteAllBytesAsync(FilePath, Data(100));
            OpenVaultFile file = await OpenVaultFile.OpenAsync(vault.Manager, FilePath, asStream);

            vault.Recorder.BeforeCall = name =>
            {
                if (name is nameof(IStorage.GetFileInfoAsync) or nameof(IStorage.TryGetFileInfoAsync))
                {
                    throw new IOException("The connection was lost.");
                }
            };
            await file.WriteAsync(0, content[..Block]);
            await file.FlushAsync();
            await file.WriteAsync(Block, content[Block..]);
            await file.CloseAsync();
            vault.Recorder.BeforeCall = null;

            CollectionAssert.AreEqual(content, await vault.Manager.ReadAllBytesAsync(FilePath));
        }
    }
}
