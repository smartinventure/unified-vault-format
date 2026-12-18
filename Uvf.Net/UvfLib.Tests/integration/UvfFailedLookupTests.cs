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
    /// <summary>A lookup that fails never counts as "the file does not exist" where a file is created or replaced.</summary>
    [TestClass]
    public class UvfFailedLookupTests
    {
        /// <summary>The lookup of the parent's dir.uvf fails as on a real disk: the folder cannot be searched for a moment.</summary>
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task AppendAllTextAsync_ParentUnreadableForAMoment_KeepsTheFile(bool hidden)
        {
            if (!hidden && (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess))
            {
                Assert.Inconclusive("Needs Unix permissions that apply to the user.");
            }

            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync("/dir");
            await vault.Manager.WriteAllTextAsync("/dir/file", "old");
            var before = Snapshot(vault);

            using (new MomentaryFault(vault, ReferenceDirUvf(vault), hidden))
            {
                await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.AppendAllTextAsync("/dir/file", "new"));
            }

            AssertUnchanged(before, vault);
            Assert.AreEqual("old", await vault.Manager.ReadAllTextAsync("/dir/file"));
        }

        /// <summary>A disk that answers "no" to the exists check although the file is there, as after an I/O error.</summary>
        [TestMethod]
        public async Task OpenRandomWrite_FileUnreadableForAMoment_KeepsTheFile()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            var before = Snapshot(vault);

            vault.Recorder.ClearCalls();
            FailOn(vault, new[] { nameof(IStorage.TryGetFileInfoAsync) }, _ => true);
            await Assert.ThrowsExceptionAsync<IOException>(async () =>
            {
                await using Stream stream = await vault.Manager.OpenWriteAsync("/file", requestRandomWrite: true);
            });
            vault.Recorder.BeforeCall = null;

            CollectionAssert.DoesNotContain(vault.Recorder.Calls, nameof(IStorage.FileExistsAsync));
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

            // The second one is the look into the folder of the entry.
            int listings = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.ReadDirAsync) && ++listings == 2)
                {
                    throw new OperationCanceledException();
                }
            };

            await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => vault.Manager.ListDirectoryAsync("/"));
        }
    }
}
