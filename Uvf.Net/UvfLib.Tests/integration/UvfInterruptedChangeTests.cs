using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// An operation that is interrupted before any of its changes leaves entries that work, loses nothing, and can be
    /// repeated. What stays in the storage is harmless.
    /// </summary>
    [TestClass]
    public class UvfInterruptedChangeTests
    {
        private const string Short = "/short";
        private const string Data = "=0102030405";
        private static readonly string Long = "/" + new string('L', 200);
        private static readonly string OtherLong = "/" + new string('O', 200);

        public static IEnumerable<object[]> Names =>
            from name in new[] { Short, Long }
            from staysDown in new[] { false, true }
            select new object[] { name, staysDown };

        public static IEnumerable<object[]> Moves =>
            from names in new[] { (Short, "/other"), (Short, Long), (Long, Short), (Long, OtherLong) }
            from overwrite in new[] { false, true }
            from staysDown in new[] { false, true }
            select new object[] { names.Item1, names.Item2, overwrite, staysDown };

        [TestMethod]
        [DynamicData(nameof(Names))]
        public Task CreateDirectory_Interrupted_WorksOrDoesNotExist(string path, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            vault => vault.Manager.WriteAllBytesAsync("/keep", Content),
            vault => vault.Manager.CreateDirectoryAsync(path),
            async (vault, change) =>
            {
                string[] tree = (await VaultTree.ReadAsync(vault)).ToArray();
                Assert.AreEqual(tree.Contains(path + "/"), await vault.Manager.DirectoryExistsAsync(path), change);

                await vault.Manager.CreateDirectoryAsync(path);
                await vault.Manager.WriteAllBytesAsync(path + "/file", Content);
                await AssertTreeAsync(vault, change, "/keep" + Data, path + "/", path + "/file" + Data);

                await vault.Manager.DeleteDirectoryAsync(path);
                await AssertTreeAsync(vault, change, "/keep" + Data);
            });

        /// <summary>What an interrupted creation leaves behind is not in the way of anything else.</summary>
        [TestMethod]
        [DynamicData(nameof(Names))]
        public Task CreateDirectory_Interrupted_NameAndParentStayUsable(string path, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            async vault =>
            {
                await vault.Manager.CreateDirectoryAsync("/parent");
                await vault.Manager.CreateDirectoryAsync("/source");
            },
            vault => vault.Manager.CreateDirectoryAsync("/parent" + path),
            async (vault, change) =>
            {
                if (!await vault.Manager.DirectoryExistsAsync("/parent" + path))
                {
                    await vault.Manager.MoveAsync("/source", "/parent", overwrite: true);
                    await AssertTreeAsync(vault, change, "/parent/");
                    await vault.Manager.WriteAllBytesAsync("/parent" + path, Content);
                    await AssertTreeAsync(vault, change, "/parent/", "/parent" + path + Data);
                }
            });

        [TestMethod]
        [DynamicData(nameof(Names))]
        public Task CreateSymlink_Interrupted_WorksOrDoesNotExist(string path, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            vault => vault.Manager.WriteAllBytesAsync("/keep", Content),
            vault => Decorator(vault).CreateSymlinkAsync(path, "target"),
            async (vault, change) =>
            {
                string[] tree = (await VaultTree.ReadAsync(vault)).ToArray();
                if (!tree.Contains($"{path} -> target"))
                {
                    await Decorator(vault).CreateSymlinkAsync(path, "target");
                }

                await AssertTreeAsync(vault, change, "/keep" + Data, $"{path} -> target");
            });

        [TestMethod]
        [DynamicData(nameof(Names))]
        public Task DeleteFile_Interrupted_WorksOrDoesNotExist(string path, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            vault => vault.Manager.WriteAllBytesAsync(path, Content),
            vault => vault.Manager.DeleteFileAsync(path),
            async (vault, change) =>
            {
                if ((await VaultTree.ReadAsync(vault)).Count > 0)
                {
                    await AssertTreeAsync(vault, change, path + Data);
                    await vault.Manager.DeleteFileAsync(path);
                }

                CollectionAssert.AreEqual(Array.Empty<string>(), (await VaultTree.ReadAsync(vault)).ToArray(), change);
                await vault.Manager.WriteAllBytesAsync(path, Content);
                await AssertTreeAsync(vault, change, path + Data);
            });

        [TestMethod]
        [DynamicData(nameof(Names))]
        public async Task DeleteDirectory_Interrupted_WorksOrDoesNotExistAndCanBeRepeated(string path, bool staysDown)
        {
            string[] inside = { path + "/", path + "/b/", path + "/b/c/", path + "/b/c/file" + Data, path + "/b/file" + Data, path + "/file" + Data };
            await StorageCrash.AtEveryChangeAsync(
                staysDown,
                vault => FillAsync(vault, path),
                vault => vault.Manager.DeleteDirectoryAsync(path),
                async (vault, change) =>
                {
                    SortedSet<string> tree = await VaultTree.ReadAsync(vault);
                    Assert.IsTrue(tree.Remove("/keep" + Data), change);
                    CollectionAssert.IsSubsetOf(tree.ToArray(), inside, change);
                    Assert.AreEqual(tree.Contains(path + "/"), await vault.Manager.DirectoryExistsAsync(path), change);

                    if (tree.Count > 0 || vault.PhysicalFolders().Any(folder => folder.EndsWith(".uvf", StringComparison.Ordinal)))
                    {
                        await vault.Manager.DeleteDirectoryAsync(path);
                        await AssertTreeAsync(vault, change, "/keep" + Data);
                    }

                    await vault.Manager.CreateDirectoryAsync(path);
                    Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(path), change);
                    await vault.Manager.WriteAllBytesAsync(path + "/new", Content);
                    await AssertTreeAsync(vault, change, "/keep" + Data, path + "/", path + "/new" + Data);
                    await vault.Manager.DeleteDirectoryAsync(path);
                    VaultTree.AssertNoOrphans(vault, change);
                });
        }

        /// <summary>Creating the directory again, without repeating the deletion first.</summary>
        [TestMethod]
        [DynamicData(nameof(Names))]
        public Task DeleteDirectory_Interrupted_DirectoryCanBeCreatedAgain(string path, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            vault => FillAsync(vault, path),
            vault => vault.Manager.DeleteDirectoryAsync(path),
            async (vault, change) =>
            {
                await vault.Manager.CreateDirectoryAsync(path);
                Assert.IsTrue(await vault.Manager.DirectoryExistsAsync(path), change);
                await vault.Manager.WriteAllBytesAsync(path + "/new", Content);
                Assert.IsTrue((await VaultTree.ReadAsync(vault)).Contains(path + "/new" + Data), change);
                await vault.Manager.DeleteDirectoryAsync(path);
                VaultTree.AssertNoOrphans(vault, change);
            });

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public Task MoveFile_Interrupted_LosesNothing(string source, string target, bool overwrite, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            async vault =>
            {
                await vault.Manager.WriteAllBytesAsync(source, Content);
                if (overwrite)
                {
                    await vault.Manager.WriteAllBytesAsync(target, new byte[] { 9 });
                }
            },
            vault => vault.Manager.MoveAsync(source, target, overwrite),
            (vault, change) => AssertMovedOrNotAsync(vault, change, source, target, overwrite, new[] { Data }, overwrite ? new[] { "=09" } : null));

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public Task MoveDirectory_Interrupted_LosesNothing(string source, string target, bool overwrite, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            async vault =>
            {
                await vault.Manager.CreateDirectoryAsync(source);
                await vault.Manager.WriteAllBytesAsync(source + "/file", Content);
                if (overwrite)
                {
                    await vault.Manager.CreateDirectoryAsync(target);
                }
            },
            vault => vault.Manager.MoveAsync(source, target, overwrite),
            (vault, change) => AssertMovedOrNotAsync(
                vault, change, source, target, overwrite, new[] { "/", "/file" + Data }, overwrite ? new[] { "/" } : null));

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public Task MoveSymlink_Interrupted_LosesNothing(string source, string target, bool overwrite, bool staysDown) => StorageCrash.AtEveryChangeAsync(
            staysDown,
            async vault =>
            {
                await Decorator(vault).CreateSymlinkAsync(source, "new");
                if (overwrite)
                {
                    await Decorator(vault).CreateSymlinkAsync(target, "old");
                }
            },
            vault => vault.Manager.MoveAsync(source, target, overwrite),
            (vault, change) => AssertMovedOrNotAsync(
                vault, change, source, target, overwrite, new[] { " -> new" }, overwrite ? new[] { " -> old" } : null));

        private static async Task AssertMovedOrNotAsync(
            RecordedVault vault, string change, string source, string target, bool overwrite, string[] moved, string[]? replaced)
        {
            string[] tree = (await VaultTree.ReadAsync(vault)).ToArray();
            string[] done = Entries(target, moved);
            if (!tree.SequenceEqual(done))
            {
                // The source is untouched. What it was to replace may be gone already.
                string[][] allowed = { Entries(source, moved), Entries(source, moved).Concat(Entries(target, replaced ?? moved)).ToArray() };
                Assert.IsTrue(
                    allowed.Any(entries => entries.OrderBy(entry => entry, StringComparer.Ordinal).SequenceEqual(tree)),
                    $"{change}: {string.Join(", ", tree)}");
                await vault.Manager.MoveAsync(source, target, overwrite);
            }

            CollectionAssert.AreEqual(done, (await VaultTree.ReadAsync(vault)).ToArray(), change);
        }

        private static string[] Entries(string path, string[] parts) => parts.Select(part => path + part).ToArray();

        private static async Task FillAsync(RecordedVault vault, string path)
        {
            await vault.Manager.WriteAllBytesAsync("/keep", Content);
            foreach (string directory in new[] { path, path + "/b", path + "/b/c" })
            {
                await vault.Manager.CreateDirectoryAsync(directory);
                await vault.Manager.WriteAllBytesAsync(directory + "/file", Content);
            }
        }

        private static async Task AssertTreeAsync(RecordedVault vault, string change, params string[] expected)
            => CollectionAssert.AreEqual(
                expected.OrderBy(entry => entry, StringComparer.Ordinal).ToArray(), (await VaultTree.ReadAsync(vault)).ToArray(), change);
    }
}
