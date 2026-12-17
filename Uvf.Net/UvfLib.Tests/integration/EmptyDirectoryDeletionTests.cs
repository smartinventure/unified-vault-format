using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.integration
{
    /// <summary>Deleting a directory only if it is empty, as rmdir does, in both formats.</summary>
    [TestClass]
    public class EmptyDirectoryDeletionTests
    {
        private const string Directory = "/d";
        private const string FileInside = "/d/f";

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_Empty_DeletesIt(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Directory);

            await vault.Manager.DeleteEmptyDirectoryAsync(Directory);

            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync(Directory));
            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync("/")).Count());
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_HasFile_ThrowsAndKeepsEverything(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Directory);
            await vault.Manager.WriteAllBytesAsync(FileInside, Data(10));

            await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.DeleteEmptyDirectoryAsync(Directory));

            CollectionAssert.AreEqual(Data(10), await vault.Manager.ReadAllBytesAsync(FileInside));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_HasSubdirectory_Throws(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Directory);
            await vault.Manager.CreateDirectoryAsync("/d/sub");

            await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.DeleteEmptyDirectoryAsync(Directory));

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/d/sub"));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_EntryThatListingLeavesOut_ThrowsAndKeepsIt(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            string[] before = vault.PhysicalFolders();
            await vault.Manager.CreateDirectoryAsync(Directory);
            string content = ContentFolderOfNewDirectory(vault, before);
            string stray = Path.Combine(content, "not-an-encrypted-name");
            File.WriteAllText(stray, "something somebody keeps here");
            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync(Directory)).Count(), "the entry must be one a listing hides");

            await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.DeleteEmptyDirectoryAsync(Directory));

            Assert.IsTrue(File.Exists(stray));
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(Directory));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_FileIsBeingCreatedInIt_ThrowsAndTheFileArrives(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync(Directory);
            // The opening of the new file, not of the directory's own files (dir.uvf, dir.c9r, dirid.c9r) on the way.
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.OpenAsync), path => !Path.GetFileName(path).StartsWith("dir", StringComparison.Ordinal));
            Task writing = Task.Run(() => vault.Manager.WriteAllBytesAsync(FileInside, Data(10)));
            await gate.Reached;

            try
            {
                await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.DeleteEmptyDirectoryAsync(Directory));
            }
            finally
            {
                gate.Open();
            }

            await writing;
            CollectionAssert.AreEqual(Data(10), await vault.Manager.ReadAllBytesAsync(FileInside));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_Missing_ThrowsDirectoryNotFound(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);

            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.Manager.DeleteEmptyDirectoryAsync("/missing"));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_File_ThrowsDirectoryNotFoundAndKeepsIt(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.WriteAllBytesAsync("/f", Data(10));

            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.Manager.DeleteEmptyDirectoryAsync("/f"));

            Assert.IsTrue(await vault.Manager.FileExistsAsync("/f"));
        }

        [DataTestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task DeleteEmptyDirectoryAsync_Root_ThrowsArgumentException(TestVaultFormat format)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(format);

            await Assert.ThrowsExceptionAsync<ArgumentException>(() => vault.Manager.DeleteEmptyDirectoryAsync("/"));
        }

        /// <summary>The content folder (d/XX/YYYY...) that creating a directory has added.</summary>
        private static string ContentFolderOfNewDirectory(RecordedVault vault, string[] before)
        {
            string dataFolder = Path.Combine(vault.DirectoryPath, "d");
            return vault.PhysicalFolders()
                .Except(before)
                .Single(folder => Path.GetDirectoryName(Path.GetDirectoryName(folder)) == dataFolder);
        }
    }
}
