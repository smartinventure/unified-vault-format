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
    /// <summary>Names whose encrypted form does not fit into a file name of the storage (255 bytes).</summary>
    [TestClass]
    public class UvfLongNameTests
    {
        [TestMethod]
        [DataRow(172, false)]
        [DataRow(173, false)]
        [DataRow(175, false)]
        [DataRow(200, false)]
        [DataRow(240, false)]
        [DataRow(240, true)]
        public async Task MoveAsync_FileToLongNameWithExtension_Moves(int length, bool overwrite)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string path = LongPath(length, ".txt");
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            if (overwrite)
            {
                await vault.Manager.WriteAllBytesAsync(path, new byte[100]);
            }

            await vault.Manager.MoveAsync("/file", path, overwrite);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(path));
            Assert.IsFalse(await vault.Manager.FileExistsAsync("/file"));
        }

        [TestMethod]
        public async Task MoveAsync_LongNameInUse_Throws()
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync("/file", Content);
            await vault.Manager.WriteAllBytesAsync(LongPath(200, ".txt"), Content);
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<IOException>(
                () => vault.Manager.MoveAsync("/file", LongPath(200, ".txt"), overwrite: false));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow(".dir")]
        public async Task Create_FolderNameTooLong_ThrowsAndWritesNothing(string extension)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            string path = LongPath(173, extension);
            var before = Snapshot(vault);

            Func<Task>[] operations =
            {
                () => vault.Manager.CreateDirectoryAsync(path),
                () => Decorator(vault).CreateSymlinkAsync(path, "target"),
                () => vault.Manager.MoveAsync("/dir", path, overwrite: true),
            };
            foreach (Func<Task> operation in operations)
            {
                await AssertThrowsIOExceptionAsync(operation);
                AssertUnchanged(before, vault);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task MoveAsync_FileToLongNameWithoutExtension_ThrowsAndChangesNothing(bool overwrite)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.MoveAsync("/dir/a.txt", LongPath(173, ""), overwrite));

            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow(".dir")]
        public async Task Lookup_BelowDirectoryWithLongName_FindsNothing(string extension)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string path = LongPath(173, extension) + "/file";

            Assert.IsNull(await vault.Manager.EncryptingStorage.TryGetFileInfoAsync(path));
            Assert.IsFalse(await vault.Manager.FileExistsAsync(path));
            await Assert.ThrowsExceptionAsync<FileNotFoundException>(() => OpenAsync(vault, path, OpenFlags.ReadOnly));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("/new")]
        public async Task CreateFile_LongNameWithExtension_Works(string parent)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string path = parent + LongPath(200, ".txt");

            await using (Stream stream = await OpenAsync(vault, path, OpenFlags.Create | OpenFlags.WriteOnly))
            {
                await stream.WriteAsync(new[] { (byte)'a' });
            }

            await vault.Manager.AppendAllTextAsync(path, "b");

            Assert.AreEqual("ab", await vault.Manager.ReadAllTextAsync(path));
        }

        /// <summary>Only names with an extension are shortened.</summary>
        [TestMethod]
        [DataRow("")]
        [DataRow("/new")]
        public async Task CreateFile_LongNameWithoutExtension_ThrowsAndWritesNothing(string parent)
        {
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string path = parent + LongPath(200, "");
            var before = Snapshot(vault);

            await AssertThrowsIOExceptionAsync(() => vault.Manager.AppendAllTextAsync(path, "b"));
            AssertUnchanged(before, vault);
            await AssertThrowsIOExceptionAsync(() => OpenAsync(vault, path, OpenFlags.Create | OpenFlags.WriteOnly));
            AssertUnchanged(before, vault);
        }

        [TestMethod]
        [DataRow(100)]
        [DataRow(140)]
        [DataRow(160)]
        [DataRow(170)]
        public async Task DeleteDirectoryAsync_LongNameWithDot_DeletesOnlyThatOne(int length)
        {
            await using var vault = await CreateWithDirectoryAsync(LongPath(length, ".dix"));
            string path = LongPath(length, ".dir");
            var before = Snapshot(vault);
            await vault.Manager.CreateDirectoryAsync(path);
            await vault.Manager.WriteAllBytesAsync(path + "/a.txt", Content);

            await vault.Manager.EncryptingStorage.DeleteDirectoryAsync(path);

            // Empty d/XX folders may stay; every file and every folder of an entry must be as before.
            AssertUnchanged(before, vault, ignoreEmptyShards: true);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(LongPath(length, ".dix") + "/a.txt"));
        }

        private static string LongPath(int length, string extension) => "/" + new string('a', length - extension.Length) + extension;

        private static Task<Stream> OpenAsync(RecordedVault vault, string path, OpenFlags flags)
            => ((IStreamStorage)vault.Manager.EncryptingStorage).OpenAsync(path, flags, CancellationToken.None);

        private static async Task AssertThrowsIOExceptionAsync(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (IOException)
            {
                return; // also a derived type
            }

            Assert.Fail("No exception.");
        }

    }
}
