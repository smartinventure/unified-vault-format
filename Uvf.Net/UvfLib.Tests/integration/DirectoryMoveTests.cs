using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Moving a directory keeps everything below it readable under the new path, with the rules of a POSIX rename.
    /// File servers create directories under a temporary name and rename them, so this is on the common path.
    /// </summary>
    [TestClass]
    public class DirectoryMoveTests
    {
        private static readonly byte[] Content = { 1, 2, 3, 4, 5 };

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_RenameEmptyDirectory_OnlyNewNameExists(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync("/old");

            await vault.Manager.MoveAsync("/old", "/new", overwrite: true);

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/new"));
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/old"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_RenameNestedDirectory_KeepsSiblings(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateDirectoriesAsync(vault, "/parent", "/parent/x1");
            await vault.Manager.WriteAllBytesAsync("/parent/sibling.bin", Content);

            await vault.Manager.MoveAsync("/parent/x1", "/parent/x2", overwrite: true);

            CollectionAssert.AreEquivalent(new[] { "sibling.bin", "x2" }, await NamesAsync(vault, "/parent"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_TreeIntoOtherParent_ContentReadableAtNewPath(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateDirectoriesAsync(vault, "/a", "/a/tree", "/a/tree/deeper");
            await vault.Manager.CreateDirectoryAsync("/b");
            await vault.Manager.WriteAllBytesAsync("/a/tree/top.bin", Content);
            await vault.Manager.WriteAllBytesAsync("/a/tree/deeper/leaf.bin", Content);

            await vault.Manager.MoveAsync("/a/tree", "/b/moved", overwrite: true);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/b/moved/top.bin"));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/b/moved/deeper/leaf.bin"));
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/a/tree"));
            Assert.AreEqual(0, (await NamesAsync(vault, "/a")).Length);
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_SambaStyleTemporaryName_ResultIsUsable(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateDirectoriesAsync(vault, "/share", "/share/sub");

            // In a UVF vault, Windows refuses names with a colon.
            string temporary = OperatingSystem.IsWindows() && format == TestVaultFormat.Uvf
                ? "/share/sub/.__TMPNAME_D_9577%6063686373490437066_deeper"
                : "/share/sub/.::TMPNAME:D:9577%6063686373490437066:deeper";

            await vault.Manager.CreateDirectoryAsync(temporary);
            await vault.Manager.MoveAsync(temporary, "/share/sub/deeper", overwrite: true);
            await vault.Manager.WriteAllBytesAsync("/share/sub/deeper/file.bin", Content);

            CollectionAssert.AreEqual(new[] { "deeper" }, await NamesAsync(vault, "/share/sub"));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/share/sub/deeper/file.bin"));
        }

        // Both formats store such a name under its hash.
        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_LongNames_RoundTripThroughShortening(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            string longName = "/" + new string('L', 180);
            await vault.Manager.CreateDirectoryAsync("/short");
            await vault.Manager.WriteAllBytesAsync("/short/inner.bin", Content);

            await vault.Manager.MoveAsync("/short", longName, overwrite: true);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(longName + "/inner.bin"));
            CollectionAssert.AreEqual(new[] { longName.TrimStart('/') }, await NamesAsync(vault, "/"));

            await vault.Manager.MoveAsync(longName, "/back", overwrite: true);
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/back/inner.bin"));
            CollectionAssert.AreEqual(new[] { "back" }, await NamesAsync(vault, "/"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_OverEmptyDirectory_ReplacesIt(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync("/src");
            await vault.Manager.WriteAllBytesAsync("/src/f.bin", Content);
            await vault.Manager.CreateDirectoryAsync("/dst");

            await vault.Manager.MoveAsync("/src", "/dst", overwrite: true);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/dst/f.bin"));
            CollectionAssert.AreEqual(new[] { "dst" }, await NamesAsync(vault, "/"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_OverNonEmptyDirectory_FailsAndChangesNothing(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await vault.Manager.CreateDirectoryAsync("/src");
            await vault.Manager.WriteAllBytesAsync("/dst/keep.bin", Content);

            await Assert.ThrowsExceptionAsync<DirectoryNotEmptyException>(() => vault.Manager.MoveAsync("/src", "/dst", overwrite: true));

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/dst/keep.bin"));
            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/src"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task MoveAsync_IntoItself_Fails(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateDirectoriesAsync(vault, "/loop", "/loop/inner");

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync("/loop", "/loop/inner/x", overwrite: true));

            Assert.IsTrue(await vault.Manager.DirectoryExistsAsync("/loop/inner"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task DeleteDirectoryAsync_Nested_RemovesOnlyThatDirectory(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            await CreateDirectoriesAsync(vault, "/outer", "/outer/inner", "/outer/keep");

            await vault.Manager.EncryptingStorage.DeleteDirectoryAsync("/outer/inner");

            CollectionAssert.AreEqual(new[] { "keep" }, await NamesAsync(vault, "/outer"));
        }

        [TestMethod]
        [DataRow(TestVaultFormat.Cryptomator)]
        [DataRow(TestVaultFormat.Uvf)]
        public async Task CreateDirectoryAsync_LongName_ListsAndHoldsFiles(TestVaultFormat format)
        {
            await using var vault = await RecordedVault.CreateAsync(format);
            string longName = "/" + new string('N', 180);

            await vault.Manager.CreateDirectoryAsync(longName);
            await vault.Manager.WriteAllBytesAsync(longName + "/f.bin", Content);

            CollectionAssert.AreEqual(new[] { longName.TrimStart('/') }, await NamesAsync(vault, "/"));
            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync(longName + "/f.bin"));
        }

        // One level per call, as a filesystem adapter creates them; UVF does not create missing parents.
        private static async Task CreateDirectoriesAsync(RecordedVault vault, params string[] paths)
        {
            foreach (string path in paths)
            {
                await vault.Manager.CreateDirectoryAsync(path);
            }
        }

        private static async Task<string[]> NamesAsync(RecordedVault vault, string path)
        {
            var entries = await vault.Manager.ListDirectoryAsync(path);
            return entries.Select(e => e.Filename).ToArray();
        }
    }
}
