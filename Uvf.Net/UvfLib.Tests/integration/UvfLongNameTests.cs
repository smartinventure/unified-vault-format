using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Streaming;
using UvfLib.Core.Jwe;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Names whose encrypted form does not fit into a file name of the storage (255 bytes): they are shortened, or
    /// refused before anything is written if the vault has name shortening turned off.
    /// </summary>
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
        public async Task CreateFolder_NameTooLongWithoutShortening_ThrowsAndWritesNothing(string extension)
        {
            await using var vault = await CreateWithoutShorteningAsync();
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
                await AssertTooLongAsync(operation);
                AssertUnchanged(before, vault);
            }
        }

        [TestMethod]
        [DataRow(false, "")]
        [DataRow(true, "")]
        [DataRow(true, ".txt")]
        public async Task MoveAsync_FileToTooLongNameWithoutShortening_ThrowsAndChangesNothing(bool overwrite, string extension)
        {
            await using var vault = await CreateWithoutShorteningAsync();
            var before = Snapshot(vault);

            await AssertTooLongAsync(() => vault.Manager.MoveAsync("/dir/a.txt", LongPath(173, extension), overwrite));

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

        /// <summary>Also not the folder the file would be in.</summary>
        [TestMethod]
        [DataRow("", "")]
        [DataRow("/new", "")]
        [DataRow("/new", ".txt")]
        public async Task CreateFile_TooLongNameWithoutShortening_ThrowsAndWritesNothing(string parent, string extension)
        {
            await using var vault = await CreateWithoutShorteningAsync();
            string path = parent + LongPath(200, extension);
            var before = Snapshot(vault);
            Func<Task>[] operations =
            {
                () => vault.Manager.WriteAllBytesAsync(path, Content),
                () => vault.Manager.AppendAllTextAsync(path, "b"),
                () => OpenAsync(vault, path, OpenFlags.Create | OpenFlags.WriteOnly),
            };

            foreach (Func<Task> operation in operations)
            {
                await AssertTooLongAsync(operation);
                AssertUnchanged(before, vault);
            }
        }

        /// <summary>172 bytes are stored as 255, the most a common file system allows.</summary>
        [TestMethod]
        [DataRow(null)]
        [DataRow(-1)]
        public async Task Create_LongestNameWithoutShortening_IsStoredAsItIs(int? threshold)
        {
            await using var vault = await CreateWithoutShorteningAsync(threshold);
            string path = LongPath(172, string.Empty);

            await vault.Manager.WriteAllBytesAsync(path, Content);

            Assert.IsTrue(vault.PhysicalFiles().Any(stored => Path.GetFileName(stored).Length == 255));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(path));
            await AssertTooLongAsync(() => vault.Manager.WriteAllBytesAsync(path + "x", Content));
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

        /// <summary>With /dir/a.txt.</summary>
        private static async Task<RecordedVault> CreateWithoutShorteningAsync(int? threshold = null)
        {
            RecordedVault vault = await RecordedVault.CreateAsync(
                TestVaultFormat.Uvf, UvfVaultOptions.Default with { NameShorteningThreshold = threshold });
            await vault.Manager.WriteAllBytesAsync("/dir/a.txt", Content);
            return vault;
        }

        private static async Task AssertTooLongAsync(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (IOException ex)
            {
                Assert.IsTrue(ex is PathTooLongException || ex.InnerException is PathTooLongException, ex.ToString());
                return;
            }

            Assert.Fail("No exception.");
        }

        private static string LongPath(int length, string extension) => "/" + new string('a', length - extension.Length) + extension;

        private static Task<Stream> OpenAsync(RecordedVault vault, string path, OpenFlags flags)
            => ((IStreamStorage)vault.Manager.EncryptingStorage).OpenAsync(path, flags, CancellationToken.None);
    }
}
