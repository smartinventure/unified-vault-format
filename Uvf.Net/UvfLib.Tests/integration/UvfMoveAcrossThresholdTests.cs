using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>A move between names that are stored as they are and names that are shortened.</summary>
    [TestClass]
    public class UvfMoveAcrossThresholdTests
    {
        private const string Short = "/short";
        private const string OtherShort = "/other";
        private static readonly string Long = "/" + new string('L', 200);
        private static readonly string OtherLong = "/" + new string('O', 200);

        [TestMethod]
        [DataRow(false, true, false)]
        [DataRow(false, true, true)]
        [DataRow(true, false, false)]
        [DataRow(true, false, true)]
        [DataRow(true, true, false)]
        [DataRow(true, true, true)]
        public async Task Move_AcrossThreshold_LeavesOneNodeAndNoOrphan(bool isSourceLong, bool isTargetLong, bool overwrite)
        {
            string source = isSourceLong ? Long : Short;
            string target = isTargetLong ? OtherLong : OtherShort;

            await using (var files = await RecordedVault.CreateAsync(TestVaultFormat.Uvf))
            {
                await files.Manager.WriteAllBytesAsync(source, Content);
                if (overwrite)
                {
                    await files.Manager.WriteAllBytesAsync(target, new byte[] { 9 });
                }

                await files.Manager.MoveAsync(source, target, overwrite);
                await AssertTreeAsync(files, target + "=0102030405");
            }

            await using (var directories = await CreateWithDirectoryAsync(source))
            {
                if (overwrite)
                {
                    await directories.Manager.CreateDirectoryAsync(target);
                }

                await directories.Manager.MoveAsync(source, target, overwrite);
                await AssertTreeAsync(directories, target + "/", target + "/a.txt=0102030405");
            }

            await using var links = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await Decorator(links).CreateSymlinkAsync(source, "new");
            if (overwrite)
            {
                await Decorator(links).CreateSymlinkAsync(target, "old");
            }

            await links.Manager.MoveAsync(source, target, overwrite);
            await AssertTreeAsync(links, target + " -> new");
        }

        /// <summary>A local disk and SFTP delete the target first and rename then.</summary>
        [TestMethod]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task MoveFile_TargetDeletedThenRenameFails_ThrowsAndKeepsTheSource(bool isSourceLong, bool isTargetLong)
        {
            string source = isSourceLong ? Long : Short;
            string target = isTargetLong ? OtherLong : OtherShort;
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.WriteAllBytesAsync(target, new byte[100]);
            string storedTarget = vault.PhysicalFiles().Where(IsContent).OrderByDescending(path => new FileInfo(path).Length).First(
                path => !path.EndsWith(".original.uvf", StringComparison.Ordinal));
            await vault.Manager.WriteAllBytesAsync(source, Content);
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(StorageLib.Abstractions.IStorage.MoveAsync))
                {
                    File.Delete(storedTarget);
                    throw new IOException("The rename failed.");
                }
            };

            IOException error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync(source, target, overwrite: true));
            vault.Recorder.BeforeCall = null;

            Assert.AreEqual("The rename failed.", error.Message);
            CollectionAssert.AreEqual(new[] { source + "=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
            await vault.Manager.MoveAsync(source, target, overwrite: true);
            await AssertTreeAsync(vault, target + "=0102030405");
        }

        [TestMethod]
        public async Task Move_TargetExistsWithoutOverwrite_ChangesNothing()
        {
            await using var vault = await CreateWithDirectoryAsync(Long);
            await vault.Manager.WriteAllBytesAsync(OtherLong, Content);
            await Decorator(vault).CreateSymlinkAsync(Short, "target");
            var before = Snapshot(vault);
            string[] paths = { Long, OtherLong, Short };

            foreach (string source in paths)
            {
                foreach (string target in paths)
                {
                    await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.MoveAsync(source, target, overwrite: false));
                    AssertUnchanged(before, vault);
                }
            }
        }

        [TestMethod]
        public async Task Operations_LongNames_ChangeTheStorageInTheOrderOfTheSpec()
        {
            var letters = new Dictionary<string, string>();
            await using var vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);

            await AssertOrderAsync(
                vault, letters, () => vault.Manager.WriteAllBytesAsync(Long, Content), "OpenAsync L.original", "OpenAsync L.shortened");
            await AssertOrderAsync(
                vault,
                letters,
                () => vault.Manager.MoveAsync(Long, OtherLong, overwrite: false),
                "OpenAsync O.original",
                "MoveAsync L.shortened -> O.shortened",
                "DeleteAsync L.original");
            await AssertOrderAsync(
                vault, letters, () => vault.Manager.DeleteFileAsync(OtherLong), "DeleteAsync O.shortened", "DeleteAsync O.original");

            await AssertOrderAsync(
                vault,
                letters,
                () => Decorator(vault).CreateSymlinkAsync(Long, "target"),
                "OpenAsync L.original",
                "CreateDirectoryAsync L.shortened",
                "OpenAsync L.shortened/temporary",
                "MoveAsync L.shortened/temporary -> L.shortened/symlink");
            await AssertOrderAsync(
                vault,
                letters,
                () => vault.Manager.MoveAsync(Long, OtherLong, overwrite: false),
                "OpenAsync O.original",
                "CreateDirectoryAsync O.shortened",
                "MoveAsync L.shortened/symlink -> O.shortened/symlink",
                "DeleteDirectoryAsync L.shortened",
                "DeleteAsync L.original");
            await AssertOrderAsync(
                vault,
                letters,
                () => vault.Manager.DeleteFileAsync(OtherLong),
                "DeleteAsync O.shortened/symlink",
                "DeleteDirectoryAsync O.shortened",
                "DeleteAsync O.original");
        }

        /// <param name="letters">Gives the first long name that is created the letter L, the second one O.</param>
        private static async Task AssertOrderAsync(
            RecordedVault vault, Dictionary<string, string> letters, Func<Task> operation, params string[] expected)
        {
            string[] before = vault.PhysicalFiles().Select(path => Path.GetFileName(path)).ToArray();
            vault.Recorder.ClearCalls();

            await operation();

            string[] changes = vault.Recorder.Changes.ToArray();
            string[] hashes = vault.PhysicalFiles().Select(path => Path.GetFileName(path)).Concat(before)
                .Where(name => name.EndsWith(".original.uvf", StringComparison.Ordinal)).Select(name => name[..32]).Distinct().ToArray();
            for (int i = 0; i < changes.Length; i++)
            {
                string change = Regex.Replace(changes[i], @"/d/../.{30}/", string.Empty);
                foreach (string hash in hashes)
                {
                    if (letters.TryAdd(hash, letters.Count == 0 ? "L" : "O"))
                    {
                        Assert.IsTrue(letters.Count <= 2);
                    }

                    change = change.Replace(hash, letters[hash], StringComparison.Ordinal);
                }

                change = Regex.Replace(change, @"symlink\.uvf\.[0-9a-f]{32}\.tmp", "temporary");
                changes[i] = change.Replace(".uvf", string.Empty, StringComparison.Ordinal);
            }

            CollectionAssert.AreEqual(expected, changes, string.Join("\n", changes));
        }

        private static async Task AssertTreeAsync(RecordedVault vault, params string[] expected)
        {
            CollectionAssert.AreEqual(expected, (await VaultTree.ReadAsync(vault)).ToArray());
            VaultTree.AssertNoOrphans(vault);
        }
    }
}
