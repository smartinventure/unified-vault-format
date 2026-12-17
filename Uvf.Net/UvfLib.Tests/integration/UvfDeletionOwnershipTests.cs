using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Tests.Uvf;
using static UvfLib.Tests.integration.StoredEntries;
using static UvfLib.Tests.integration.StoredDirectory;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A dir.uvf also works where somebody copied it to. Deleting a directory deletes only content that an entry leads to
    /// which a listing shows.
    /// </summary>
    [TestClass]
    public class UvfDeletionOwnershipTests
    {
        private static readonly string LongName = new('n', 180);

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task DeleteDirectory_ConflictingCopyOfMovedDirectory_KeepsItsContent(bool isLong, bool isListedFirst)
        {
            string name = isLong ? LongName : "abc";
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync("/P");
            await vault.Manager.CreateDirectoryAsync("/Q");
            StoredDirectory moved = await CreateAsync(vault, "/P/" + name);
            await vault.Manager.WriteAllBytesAsync($"/P/{name}/file", Content);
            moved.CopyFolderTo(moved.ConflictingName);
            await vault.Manager.MoveAsync("/P/" + name, "/Q/" + name, overwrite: false);
            if (isListedFirst)
            {
                Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync("/P")).Count());
            }

            await vault.Manager.DeleteDirectoryAsync("/P");

            CollectionAssert.AreEqual(
                new[] { "/Q/", $"/Q/{name}/", $"/Q/{name}/file=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
            VaultTree.AssertNoOrphans(vault);
        }

        [TestMethod]
        public async Task DeleteDirectory_FolderCopiedFromAnotherDirectory_KeepsItsContent()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync("/Q");
            StoredDirectory original = await CreateAsync(vault, "/Q/abc");
            await vault.Manager.WriteAllBytesAsync("/Q/abc/file", Content);
            var before = Snapshot(vault);
            StoredDirectory deleted = await CreateAsync(vault, "/P");
            await vault.Manager.WriteAllBytesAsync("/P/file", Content);
            original.CopyFolderTo(Path.Combine(deleted.Content, Path.GetFileName(original.Folder)));

            await vault.Manager.DeleteDirectoryAsync("/P");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        public async Task DeleteDirectory_LongNameWithoutSidecar_KeepsItsContent()
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync("/P");
            StoredDirectory hidden = await CreateAsync(vault, "/P/" + LongName);
            await vault.Manager.WriteAllBytesAsync($"/P/{LongName}/file", Content);
            File.Delete(hidden.Folder.Replace(".shortened", ".original", StringComparison.Ordinal));
            string[] content = Directory.GetFiles(hidden.Content);

            await vault.Manager.DeleteDirectoryAsync("/P");

            Assert.AreEqual(0, (await vault.Manager.ListDirectoryAsync("/")).Count());
            CollectionAssert.AreEquivalent(content, Directory.GetFiles(hidden.Content));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task DeleteDirectory_InterruptedDeletionUnderForeignName_KeepsItsContent(bool isEmpty)
        {
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            StoredDirectory original = await CreateAsync(vault, "/Q");
            if (!isEmpty)
            {
                await vault.Manager.WriteAllBytesAsync("/Q/file", Content);
            }

            var before = Snapshot(vault);
            StoredDirectory deleted = await CreateAsync(vault, "/P");
            string foreign = Path.Combine(deleted.Content, "abc.uvf");
            original.CopyFolderTo(foreign);
            File.Move(Path.Combine(foreign, "dir.uvf"), Path.Combine(foreign, TemporaryName));

            await vault.Manager.DeleteDirectoryAsync("/P");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/Q"));
        }

        [TestMethod]
        public async Task DeleteDirectory_InterruptedDeletionOfDirectoryWithEntries_KeepsThemAndLogsWhere()
        {
            var logger = new RecordingLogger();
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf, logger: logger);
            StoredDirectory directory = await CreateAsync(vault, "/dir");
            await vault.Manager.WriteAllBytesAsync("/dir/file", Content);
            File.Move(directory.DirFile, Path.Combine(directory.Folder, TemporaryName));
            string[] content = Directory.GetFiles(directory.Content);

            await vault.Manager.DeleteDirectoryAsync("/dir");

            Assert.IsFalse(Path.Exists(directory.Folder));
            CollectionAssert.AreEquivalent(content, Directory.GetFiles(directory.Content));
            StringAssert.Contains(string.Join("\n", logger.Entries), Path.GetFileName(directory.Content));
        }

        [TestMethod]
        public async Task DeleteDirectory_ForeignFolderWithSubfolders_IsDeletedWithTheDirectory()
        {
            await using RecordedVault vault = await CreateWithDirectoryAsync("/keep");
            var before = Snapshot(vault);
            StoredDirectory directory = await CreateAsync(vault, "/dir");
            string foreign = Path.Combine(directory.Content, "@eaDir", "sub");
            Directory.CreateDirectory(foreign);
            File.WriteAllText(Path.Combine(foreign, "thumb"), "x");
            File.WriteAllText(Path.Combine(directory.Content, ".DS_Store"), "x");

            await vault.Manager.DeleteDirectoryAsync("/dir");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task MoveDirectory_StorageCopiesAndCannotDeleteTheSource_LeavesOneEntry(bool isRepeated)
        {
            await using RecordedVault vault = await CreateWithDirectoryAsync("/source");
            vault.Recorder.BeforeMove = (source, target) =>
            {
                if (Path.GetFileName(target) == "dir.uvf")
                {
                    File.Copy(vault.DirectoryPath + source, vault.DirectoryPath + target);
                    throw new IOException("Copied, but the source cannot be deleted.");
                }
            };

            await AssertThrowsIOExceptionAsync(() => vault.Manager.MoveAsync("/source", "/target", overwrite: false));

            vault.Recorder.BeforeMove = null;
            CollectionAssert.AreEqual(
                new[] { "/source/", "/source/a.txt=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
            if (isRepeated)
            {
                await vault.Manager.MoveAsync("/source", "/target", overwrite: false);
                CollectionAssert.AreEqual(
                    new[] { "/target/", "/target/a.txt=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
                VaultTree.AssertNoOrphans(vault);
            }
        }

        private static string TemporaryName => $"dir.uvf.{Guid.NewGuid():N}.tmp";
    }
}
