using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Streaming;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>Creating something where a UVF vault already has an entry never loses stored data, also when it is unclear what is there.</summary>
    [TestClass]
    public class UvfExistingEntryTests
    {
        private const string NfcPath = "/Caf\u00E9";
        private const string NfdPath = "/Cafe\u0301";

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CreateDirectoryAsync_ContentDirectoryMissing_RestoresItWithTheSameId(bool interrupted)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            var original = Snapshot(vault);
            FailOn(vault, new[] { nameof(IStorage.DeleteDirectoryAsync) }, call => call == 2);
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.EncryptingStorage.DeleteDirectoryAsync("/dir"));
            vault.Recorder.BeforeCall = null;
            byte[] reference = File.ReadAllBytes(ReferenceDirUvf(vault));
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/dir"));

            if (interrupted)
            {
                FailOn(vault, new[] { nameof(IStorage.WriteAsync) }, call => call == 1);
                await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync("/dir"));
                vault.Recorder.BeforeCall = null;
            }

            await vault.Manager.CreateDirectoryAsync("/dir");

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/dir"));
            CollectionAssert.AreEqual(reference, File.ReadAllBytes(ReferenceDirUvf(vault)));

            // The content directory is named after the ID, so the same folders mean the same ID.
            CollectionAssert.AreEqual(
                original.Where(entry => entry.EndsWith('/')).ToArray(), Snapshot(vault).Where(entry => entry.EndsWith('/')).ToArray());
            string copy = vault.PhysicalFiles().Single(path => Path.GetFileName(path) == "dir.uvf" && path != ReferenceDirUvf(vault));
            CollectionAssert.AreNotEqual(reference, File.ReadAllBytes(copy));
        }

        [TestMethod]
        public async Task CreateDirectoryAsync_Nested_WalksThePathOnce()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string path = "";
            foreach (string name in new[] { "a", "b", "c", "d" })
            {
                path += "/" + name;
                await vault.Manager.CreateDirectoryAsync(path);
            }

            vault.Recorder.ClearCalls();
            await vault.Manager.CreateDirectoryAsync(path + "/e");

            // One read for each of the four parents.
            Assert.AreEqual(4, vault.Recorder.Calls.Count(call => call == nameof(IStorage.ReadAsync)));
        }

        [TestMethod]
        [DataRow(NfcPath)]
        [DataRow(NfdPath)]
        public async Task CreateDirectoryAsync_ExistingDirectory_ChangesNothing(string path)
        {
            await using var vault = await CreateWithDirectoryAsync(NfcPath);
            var before = Snapshot(vault);

            await vault.Manager.CreateDirectoryAsync(path);

            AssertUnchanged(before, vault);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(NfcPath + "/a.txt"));
        }

        [TestMethod]
        [DataRow(NfcPath)]
        [DataRow(NfdPath)]
        public async Task CreateDirectoryAsync_FileInTheWay_Throws(string path)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(NfcPath, Content);
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync(path));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(NfcPath)]
        [DataRow(NfdPath)]
        public async Task CreateDirectoryAsync_SymlinkInTheWay_Throws(string path)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await Decorator(vault).CreateSymlinkAsync(NfcPath, "target");
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync(path));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(0)]
        [DataRow(40)]
        [DataRow(128)]
        public async Task CreateDirectoryAsync_DamagedDirUvf_Throws(int length)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            File.WriteAllBytes(ReferenceDirUvf(vault), new byte[length]);
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync("/dir"));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task CreateDirectoryAsync_DirUvfCannotBeOpened_Throws()
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            var before = Snapshot(vault);

            // Only the first open fails: that is the look at the existing dir.uvf, before anything is written.
            FailOn(vault, new[] { nameof(IStorage.OpenAsync) }, call => call == 1);
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync("/dir"));
            vault.Recorder.BeforeCall = null;

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow("/dir")]
        [DataRow("/new")]
        public async Task CreateDirectoryAsync_StorageErrorDuringTheCheck_Throws(string path)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            var before = Snapshot(vault);

            FailOn(vault, Lookups, _ => true);
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.CreateDirectoryAsync(path));
            vault.Recorder.BeforeCall = null;

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task CreateDirectoryAsync_LeftoverReferenceFolder_CompletesIt()
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            string reference = Path.GetDirectoryName(ReferenceDirUvf(vault))!;
            File.Delete(ReferenceDirUvf(vault));
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/dir"));
            var before = Snapshot(vault);

            await vault.Manager.CreateDirectoryAsync("/dir");

            Assert.IsTrue(File.Exists(Path.Combine(reference, "dir.uvf")));
            await vault.Manager.WriteAllBytesAsync("/dir/b.txt", Content);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/dir/b.txt"));
            CollectionAssert.IsSubsetOf(before.ToArray(), Snapshot(vault).ToArray());
        }

        [TestMethod]
        [DataRow(nameof(IStorage.CreateDirectoryAsync))]
        [DataRow(nameof(IStorage.OpenAsync))]
        [DataRow(nameof(IStorage.WriteAsync))]
        [DataRow(nameof(IStorage.MoveAsync))]
        public async Task CreateDirectoryAsync_InterruptedAnywhere_CanBeRepeated(string operation)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            int interruptions = 0;
            while (true)
            {
                string path = $"/dir{interruptions}";
                int failing = interruptions + 1;
                FailOn(vault, new[] { operation }, call => call == failing);
                try
                {
                    await vault.Manager.CreateDirectoryAsync(path);
                    break; // has fewer such calls than this
                }
                catch (IOException)
                {
                    interruptions++;
                }

                vault.Recorder.BeforeCall = null;
                await vault.Manager.CreateDirectoryAsync(path);
                Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(path), $"{operation} number {failing}");
                await vault.Manager.WriteAllBytesAsync(path + "/a.txt", Content);
            }

            Assert.AreNotEqual(0, interruptions);
        }

        [TestMethod]
        [DataRow("/dir")]
        [DataRow("/file")]
        [DataRow("/link")]
        public async Task CreateSymlinkAsync_SomethingInTheWay_Throws(string path)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            await Decorator(vault).CreateSymlinkAsync("/link", "target");
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => Decorator(vault).CreateSymlinkAsync(path, "other"));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task WriteAllBytesAsync_ManyFilesIntoANewDirectory_KeepsAll()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);

            await Task.WhenAll(Enumerable.Range(0, 16).Select(
                i => Task.Run(() => vault.Manager.WriteAllBytesAsync($"/new/{i}.txt", Content))));

            Assert.AreEqual(16, (await vault.Manager.ListDirectoryAsync("/new")).Count());
        }
    }
}
