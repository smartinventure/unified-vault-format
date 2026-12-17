using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>A deletion that was interrupted, or that meets a file it cannot read, can still be brought to its end.</summary>
    [TestClass]
    public class UvfDeletionRepeatedTests
    {
        [TestInitialize]
        public void RequireUnixPaths()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("The storage in this test needs Unix paths.");
            }
        }

        [TestMethod]
        [DataRow(EnumStorageType.Local, "/P/abc", "/P")]
        [DataRow(EnumStorageType.Rclone, "/P/abc", "/P")]
        [DataRow(EnumStorageType.Rclone, "/P/x/abc", "/P/y")]
        [DataRow(EnumStorageType.Rclone, "/P/y/abc", "/P/x")]
        public async Task DeleteDirectory_InterruptedWithAConflictingCopy_CanBeRepeated(EnumStorageType type, string path, string placeOfCopy)
        {
            await using RecordedVault vault = await CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            var before = Snapshot(vault);
            StoredDirectory deleted = await StoredDirectory.CreateAsync(vault, "/P");
            StoredDirectory x = await StoredDirectory.CreateAsync(vault, "/P/x");
            StoredDirectory y = await StoredDirectory.CreateAsync(vault, "/P/y");
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, path);
            string content = placeOfCopy == "/P" ? deleted.Content : placeOfCopy == "/P/x" ? x.Content : y.Content;
            directory.CopyFolderTo(Path.Combine(content, Path.GetFileName(directory.ConflictingName)));
            await InterruptAfterTheCommitAsync(vault, path);
            Assert.IsFalse(File.Exists(directory.DirFile));
            Assert.IsTrue(Directory.Exists(directory.Content));

            await vault.Manager.DeleteDirectoryAsync("/P");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        public async Task DeleteDirectory_InterruptedOneStillHasEntriesAndACopy_ThrowsBeforeTheFirstChange()
        {
            await using RecordedVault vault = await CreateAsync(EnumStorageType.Rclone);
            await vault.Manager.CreateDirectoryAsync("/P");
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/P/abc");
            await vault.Manager.WriteAllBytesAsync("/P/abc/file", Content);
            directory.CopyFolderTo(directory.ConflictingName);
            File.Move(directory.DirFile, Path.Combine(directory.Folder, $"dir.uvf.{Guid.NewGuid():N}.tmp"));
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/P"));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task DeleteDirectory_CopyOfDirFileIsUnreadable_IsDeletedAnyway(bool hasPermission)
        {
            await using RecordedVault vault = await CreateAsync(EnumStorageType.Local);
            await vault.Manager.CreateDirectoryAsync("/keep");
            var before = Snapshot(vault);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            await vault.Manager.WriteAllBytesAsync("/dir/file", Content);
            vault.Recorder.BeforePath = (name, path) =>
            {
                if (name == nameof(IStorage.OpenAsync) && IsCopyIn(directory, path))
                {
                    throw hasPermission ? new IOException("Input/output error") : new UnauthorizedAccessException("Permission denied");
                }
            };

            await vault.Manager.DeleteDirectoryAsync("/dir");

            AssertUnchanged(before, vault, ignoreEmptyShards: true);
        }

        [TestMethod]
        public async Task DeleteDirectory_ConnectionIsLostAtTheCopyOfDirFile_ThrowsAndKeepsTheContent()
        {
            await using RecordedVault vault = await CreateAsync(EnumStorageType.Local);
            StoredDirectory directory = await StoredDirectory.CreateAsync(vault, "/dir");
            await vault.Manager.WriteAllBytesAsync("/dir/file", Content);
            var before = Snapshot(vault);
            bool isLost = false;
            vault.Recorder.BeforePath = (name, path) =>
            {
                isLost |= name == nameof(IStorage.OpenAsync) && IsCopyIn(directory, path);
                if (isLost)
                {
                    throw new IOException("There is no connection.");
                }
            };

            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync("/dir"));

            Assert.IsTrue(isLost);
            AssertUnchanged(before, vault);
        }

        private static bool IsCopyIn(StoredDirectory directory, string path) =>
            path.Replace('\\', '/').EndsWith($"/{Path.GetFileName(directory.Content)}/dir.uvf", StringComparison.Ordinal);

        /// <summary>The connection is lost right after the dir.uvf got its temporary name.</summary>
        private static async Task InterruptAfterTheCommitAsync(RecordedVault vault, string path)
        {
            bool isCommitted = false;
            vault.Recorder.BeforeCall = name =>
            {
                if (isCommitted)
                {
                    throw new IOException("There is no connection.");
                }

                isCommitted = name == nameof(IStorage.MoveAsync);
            };
            await AssertThrowsIOExceptionAsync(() => vault.Manager.DeleteDirectoryAsync(path));
            vault.Recorder.BeforeCall = null;
            Assert.IsTrue(isCommitted);
        }

        private static Task<RecordedVault> CreateAsync(EnumStorageType type) => RecordedVault.CreateAsync(
            TestVaultFormat.Uvf, wrap: storage => type == EnumStorageType.Local ? storage : LinkFollowingStorage.Wrap(storage, type));
    }
}
