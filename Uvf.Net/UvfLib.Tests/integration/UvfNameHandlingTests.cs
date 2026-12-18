using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Tests.Uvf;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// All normalization forms of a name denote the same entry of a UVF vault, and an entry with an unusable name
    /// does not affect the others.
    /// </summary>
    [TestClass]
    public class UvfNameHandlingTests
    {
        private const string NfcName = "Caf\u00E9";
        private const string NfdName = "Cafe\u0301";
        private const string NfcPath = "/" + NfcName;
        private const string NfdPath = "/" + NfdName;

        private static readonly byte[] First = { 1, 2, 3 };
        private static readonly byte[] Second = { 4, 5, 6, 7 };

        [TestMethod]
        public async Task File_CreatedAsNfc_IsReadOverwrittenRenamedAndDeletedAsNfd()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(NfcPath, First);
            int fileCount = vault.PhysicalFiles().Length;

            Assert.IsTrue(await vault.Manager.FileExistsAsync(NfdPath));
            CollectionAssert.AreEqual(First, await vault.Manager.ReadAllBytesAsync(NfdPath));

            await vault.Manager.WriteAllBytesAsync(NfdPath, Second);
            CollectionAssert.AreEqual(Second, await vault.Manager.ReadAllBytesAsync(NfcPath));
            Assert.AreEqual(fileCount, vault.PhysicalFiles().Length);

            await vault.Manager.MoveAsync(NfdPath, "/renamed", overwrite: false);
            CollectionAssert.AreEqual(new[] { "renamed" }, await NamesAsync(vault, "/"));

            await vault.Manager.MoveAsync("/renamed", NfcPath, overwrite: false);
            await vault.Manager.DeleteFileAsync(NfdPath);
            Assert.AreEqual(0, (await NamesAsync(vault, "/")).Length);
        }

        [TestMethod]
        public async Task File_CreatedAsNfd_IsReportedAsNfc()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(NfdPath, First);

            CollectionAssert.AreEqual(new[] { NfcName }, await NamesAsync(vault, "/"));
            FileObject info = await vault.Manager.GetFileInfoAsync(NfdPath);
            Assert.AreEqual(NfcName, info.Filename);
            Assert.AreEqual(NfcPath, info.VirtualPath);
        }

        [TestMethod]
        public async Task Directory_CreatedAsNfc_IsUsedAsNfd()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync(NfcPath);
            await vault.Manager.WriteAllBytesAsync(NfdPath + "/inner.bin", First);

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(NfdPath));
            CollectionAssert.AreEqual(First, await vault.Manager.ReadAllBytesAsync(NfcPath + "/inner.bin"));
            FileObject inner = (await vault.Manager.ListDirectoryAsync(NfdPath)).Single();
            Assert.AreEqual(NfcPath + "/inner.bin", inner.VirtualPath);

            await vault.Manager.MoveAsync(NfdPath, "/renamed", overwrite: true);
            CollectionAssert.AreEqual(new[] { "renamed" }, await NamesAsync(vault, "/"));
            await vault.Manager.MoveAsync("/renamed", NfcPath, overwrite: true);
            await vault.Manager.DeleteDirectoryAsync(NfdPath);
            Assert.AreEqual(0, (await NamesAsync(vault, "/")).Length);
        }

        [TestMethod]
        [DataRow(NfcPath, NfdPath)]
        [DataRow(NfdPath, NfcPath)]
        public async Task MoveAsync_ToOtherFormOfTheSameName_KeepsTheEntry(string source, string destination)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(source, First);

            await vault.Manager.MoveAsync(source, destination, overwrite: true);

            CollectionAssert.AreEqual(First, await vault.Manager.ReadAllBytesAsync(destination));
            CollectionAssert.AreEqual(new[] { NfcName }, await NamesAsync(vault, "/"));
        }

        [TestMethod]
        public async Task MoveAsync_EmptyDirectoryToOtherFormOfTheSameName_KeepsIt()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync(NfcPath);

            await vault.Manager.MoveAsync(NfcPath, NfdPath, overwrite: true);

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(NfcPath));
            CollectionAssert.AreEqual(new[] { NfcName }, await NamesAsync(vault, "/"));
        }

        [TestMethod]
        public async Task MoveAsync_DirectoryIntoItselfByOtherForm_Throws()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync(NfcPath);

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.MoveAsync(NfcPath, NfdPath + "/inner", overwrite: true));

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(NfcPath));
        }

        [TestMethod]
        public async Task ReadDirAsync_EntriesWithUnusableNames_ListsTheOthersAndLogsCiphertextNames()
        {
            await using var vault = await UvfNamesOnDisk.CreateAsync();
            await vault.Storage.WriteAllBytesAsync("/good.txt", First);
            await vault.Storage.CreateDirectoryAsync("/gooddir");
            string[] unusable = new[] { "", "..", "up/secret", NfdName }.Select(Encoding.UTF8.GetBytes)
                .Append(new byte[] { (byte)'x', 0xFF })
                .Select(vault.EncryptUnchecked)
                .Append("AAAA.uvf")
                .Append("AAAAAAAAAAAAAAAAAAAAAAAAAAAA.uvf")
                .Append(vault.EncryptUnchecked(Encoding.UTF8.GetBytes("a")).Replace(".uvf", "=.uvf"))
                .Append("notes.txt")
                .ToArray();
            foreach (string ciphertextName in unusable)
            {
                vault.CopyStoredEntry("good.txt", ciphertextName);
            }

            string unusableDirectory = vault.EncryptUnchecked(Encoding.UTF8.GetBytes("secret\0dir"));
            vault.CopyStoredEntry("gooddir", unusableDirectory);
            vault.Logger.Entries.Clear();

            FileObject[] entries = (await vault.Storage.ReadDirAsync("/")).ToArray();

            CollectionAssert.AreEquivalent(new[] { "good.txt", "gooddir" }, entries.Select(entry => entry.Filename).ToArray());
            string[] errorTypes = Enumerable.Repeat("InvalidNameException", 5)
                .Append("InvalidCiphertextException")
                .Append("AuthenticationFailedException")
                .Append("InvalidCiphertextException")
                .Append("ArgumentException")
                .Append("InvalidNameException").ToArray();
            string[] expected = unusable.Append(unusableDirectory)
                .Zip(errorTypes, (name, error) => $"Skipped a directory entry that cannot be read: {name} ({error})").ToArray();
            CollectionAssert.AreEquivalent(expected, vault.Logger.Entries);
        }

        [TestMethod]
        public async Task WriteAndCreate_InvalidName_ThrowAndStoreNothing()
        {
            await using var vault = await UvfNamesOnDisk.CreateAsync();
            string[] before = vault.StoredNames();

            foreach (string path in new[] { "/secret\0name", "/secret\uD800", "/..", "/new/..", "/new/secret\0name" })
            {
                await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.WriteAllBytesAsync(path, First));
                await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.CreateDirectoryAsync(path));
                await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.CreateSymlinkAsync(path, "target"));
                Assert.IsFalse(await vault.Storage.FileExistsAsync(path));
                Assert.IsNull(await vault.Storage.TryGetFileInfoAsync(path));
            }

            CollectionAssert.AreEquivalent(before, vault.StoredNames());
        }

        [TestMethod]
        public async Task Operations_Failing_LogNoCleartextNames()
        {
            await using var vault = await UvfNamesOnDisk.CreateAsync();
            UvfLib.Master.Decorators.UvfStorageDecorator storage = vault.Storage;
            const string path = "/secretparent/secretchild.txt"; // the parent does not exist
            await storage.CreateSymlinkAsync("/secretlink", "/secrettarget");

            await storage.ReadDirAsync("/");
            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => storage.ReadDirAsync(path));
            await storage.FileExistsAsync(path);
            await storage.DirectoryExistsAsync(path);
            await storage.IsSymlinkAsync(path);
            await Assert.ThrowsExceptionAsync<IOException>(() => storage.CreateDirectoryAsync(path));
            await Assert.ThrowsExceptionAsync<IOException>(() => storage.DeleteDirectoryAsync(path));
            await Assert.ThrowsExceptionAsync<IOException>(() => storage.DeleteAsync(path));
            await Assert.ThrowsExceptionAsync<IOException>(() => storage.CreateSymlinkAsync(path, "/secrettarget"));

            Assert.AreNotEqual(0, vault.Logger.Entries.Count);
            string log = string.Join("\n", vault.Logger.Entries);
            Assert.IsFalse(log.Contains("secret", StringComparison.Ordinal), log);
        }

        private static async Task<string[]> NamesAsync(RecordedVault vault, string path)
            => (await vault.Manager.ListDirectoryAsync(path)).Select(entry => entry.Filename).ToArray();
    }
}
