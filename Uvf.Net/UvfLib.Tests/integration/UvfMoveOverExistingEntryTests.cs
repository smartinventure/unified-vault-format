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
    /// <summary>Moving something over an entry of a UVF vault never loses stored data.</summary>
    [TestClass]
    public class UvfMoveOverExistingEntryTests
    {
        [TestMethod]
        public async Task MoveAsync_DirectoryOverOneWithASkippedEntry_Throws()
        {
            await using var vault = await CreateWithDirectoryAsync("/dst");
            string stored = vault.PhysicalFiles().Single(path => IsContent(path));
            File.Move(stored, Path.Combine(Path.GetDirectoryName(stored)!, "AAAAAAAAAAAAAAAAAAAAAAAAAAAA.uvf"));
            Assert.IsFalse((await vault.Manager.ListDirectoryAsync("/dst")).Any());
            await vault.Manager.CreateDirectoryAsync("/src");
            var before = Snapshot(vault);

            await Assert.ThrowsExceptionAsync<UvfLib.Core.Api.DirectoryNotEmptyException>(() => vault.Manager.MoveAsync("/src", "/dst", overwrite: true));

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
    }
}
