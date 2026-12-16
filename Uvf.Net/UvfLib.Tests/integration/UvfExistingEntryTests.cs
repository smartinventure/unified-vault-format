using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Streaming;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Creating or moving something over an entry of a UVF vault never loses stored data, also when it is unclear what
    /// is there. Each test compares the files in the storage below.
    /// </summary>
    [TestClass]
    public class UvfExistingEntryTests
    {
        private const string NfcPath = "/Caf\u00E9";
        private const string NfdPath = "/Cafe\u0301";
        private const string StorageError = "The storage does not answer.";

        private static readonly string[] Lookups =
        {
            nameof(IStorage.FileExistsAsync), nameof(IStorage.DirectoryExistsAsync), nameof(IStorage.GetFileInfoAsync),
            nameof(IStorage.TryGetFileInfoAsync), nameof(IStorage.ReadDirAsync),
        };

        private static readonly byte[] Content = { 1, 2, 3, 4, 5 };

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
        public async Task MoveAsync_DirectoryOverOneWithASkippedEntry_Throws()
        {
            await using var vault = await CreateWithDirectoryAsync("/dst");
            string stored = vault.PhysicalFiles().Single(path => IsContent(path));
            File.Move(stored, Path.Combine(Path.GetDirectoryName(stored)!, "AAAAAAAAAAAAAAAAAAAAAAAAAAAA.uvf"));
            Assert.IsFalse((await vault.Manager.ListDirectoryAsync("/dst")).Any());
            await vault.Manager.CreateDirectoryAsync("/src");
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync("/src", "/dst", overwrite: true));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task MoveAsync_DirectoryOverOneThatCannotBeListed_Throws()
        {
            await using var vault = await CreateWithDirectoryAsync("/dst");
            await vault.Manager.CreateDirectoryAsync("/src");
            var before = Snapshot(vault);

            FailOn(vault, new[] { nameof(IStorage.ReadDirAsync) }, call => call == 1);
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync("/src", "/dst", overwrite: true));
            vault.Recorder.BeforeCall = null;

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task MoveAsync_DirectoryOverAnEmptyOne_ReplacesIt()
        {
            await using var vault = await CreateWithDirectoryAsync("/src");
            await vault.Manager.CreateDirectoryAsync("/dst");

            await vault.Manager.MoveAsync("/src", "/dst", overwrite: true);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/dst/a.txt"));
            CollectionAssert.AreEqual(new[] { "dst" }, (await vault.Manager.ListDirectoryAsync("/")).Select(entry => entry.Filename).ToArray());
        }

        [TestMethod]
        [DataRow("/dir")]
        [DataRow("/file")]
        public async Task MoveAsync_OverSymlink_Throws(string source)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            await Decorator(vault).CreateSymlinkAsync("/link", "target");
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync(source, "/link", overwrite: true));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(OpenFlags.Create | OpenFlags.ReadWrite)]
        [DataRow(OpenFlags.Create | OpenFlags.Exclusive | OpenFlags.WriteOnly)]
        public async Task OpenStream_CreateWhileLookupFails_KeepsTheFile(OpenFlags flags)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            var before = Snapshot(vault);

            FailOn(vault, Lookups, call => call == 1);
            await Assert.ThrowsExceptionAsync<IOException>(async () =>
            {
                await using Stream stream = await ((IStreamStorage)vault.Manager.EncryptingStorage).OpenAsync("/file", flags, CancellationToken.None);
            });
            vault.Recorder.BeforeCall = null;

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task AppendAllTextAsync_LookupFails_KeepsTheFile()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllTextAsync("/file", "old");
            var before = Snapshot(vault);

            FailOn(vault, Lookups, call => call == 1);
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.AppendAllTextAsync("/file", "new"));
            vault.Recorder.BeforeCall = null;

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        public async Task OpenStream_CreateInMissingDirectory_CreatesBoth()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);

            await vault.Manager.AppendAllTextAsync("/new/file", "text");

            Assert.AreEqual("text", await vault.Manager.ReadAllTextAsync("/new/file"));
        }

        [TestMethod]
        public async Task ReadDirAsync_Cancelled_Throws()
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");

            // The look for symlink.uvf, made for the entry.
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.FileExistsAsync))
                {
                    throw new OperationCanceledException();
                }
            };

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => vault.Manager.ListDirectoryAsync("/"));
        }

        [TestMethod]
        public async Task WriteAllBytesAsync_ManyFilesIntoANewDirectory_KeepsAll()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);

            await Task.WhenAll(Enumerable.Range(0, 16).Select(
                i => Task.Run(() => vault.Manager.WriteAllBytesAsync($"/new/{i}.txt", Content))));

            Assert.AreEqual(16, (await vault.Manager.ListDirectoryAsync("/new")).Count());
        }

        private static async Task<RecordedVault> CreateWithDirectoryAsync(string path)
        {
            RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync(path);
            await vault.Manager.WriteAllBytesAsync(path + "/a.txt", Content);
            return vault;
        }

        private static UvfStorageDecorator Decorator(RecordedVault vault) => (UvfStorageDecorator)vault.Manager.EncryptingStorage;

        /// <summary>Lets calls of the operations fail; the predicate gets the number of the call, from 1.</summary>
        private static void FailOn(RecordedVault vault, string[] operations, Func<int, bool> fails)
        {
            int calls = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (operations.Contains(name) && fails(++calls))
                {
                    throw new IOException(StorageError);
                }
            };
        }

        private static bool IsContent(string path) => Path.GetFileName(path) is not ("dir.uvf" or "vault.uvf" or "symlink.uvf");

        /// <summary>The dir.uvf in the folder with the encrypted name; the other copy is in the content directory.</summary>
        private static string ReferenceDirUvf(RecordedVault vault) => vault.PhysicalFiles().Single(
            path => Path.GetFileName(path) == "dir.uvf" && Path.GetDirectoryName(path)!.EndsWith(".uvf", StringComparison.Ordinal));

        private static SortedSet<string> Snapshot(RecordedVault vault) => new(
            vault.PhysicalFiles().Select(path => $"{path} {Convert.ToHexString(File.ReadAllBytes(path))}"), StringComparer.Ordinal);

        private static void AssertUnchanged(SortedSet<string> before, RecordedVault vault)
            => CollectionAssert.AreEqual(before.ToArray(), Snapshot(vault).ToArray());
    }
}
