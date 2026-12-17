using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.CryptomatorTree;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A deletion of a Cryptomator v8 directory that is interrupted at any point leaves a vault whose listing and exists
    /// checks agree, and which the next change at that name brings to its end.
    /// </summary>
    [TestClass]
    public class CryptomatorInterruptedDeletionTests
    {
        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DeleteDirectory_InterruptedAtAnyCall_StaysConsistentAndCanBeFinished(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            await vault.WriteAsync("/keep/h");
            for (int call = 1; ; call++)
            {
                string path = $"/a{call}";
                string[] before = await StoredWithoutEmptyShardsAsync(vault);
                string[] tree = await vault.TreeAsync();
                await CreateTreeAsync(vault, path);
                string[] full = await vault.TreeAsync();

                bool isInterrupted = await TryInterruptedAsync(vault, call, () => vault.Manager.DeleteDirectoryAsync(path));

                string[] left = await vault.TreeAsync();
                CollectionAssert.IsSubsetOf(left, full, $"call {call}");
                CollectionAssert.IsSubsetOf(tree, left, $"call {call}");
                await FinishAsync(vault, path, call, vault.Manager.DeleteDirectoryAsync);
                CollectionAssert.AreEqual(tree, await vault.TreeAsync(), $"call {call}");
                CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault), $"call {call}");
                if (!isInterrupted)
                {
                    break;
                }
            }
        }

        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task DeleteEmptyDirectory_InterruptedAtAnyCall_StaysConsistentAndCanBeFinished(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/keep");
            for (int call = 1; ; call++)
            {
                string path = $"/keep/{LongName}{call}";
                string[] before = await StoredWithoutEmptyShardsAsync(vault);
                await vault.Manager.CreateDirectoryAsync(path);

                bool isInterrupted = await TryInterruptedAsync(vault, call, () => vault.Manager.DeleteEmptyDirectoryAsync(path));

                string[] left = await vault.TreeAsync();
                Assert.IsTrue(left.SequenceEqual(new[] { "/keep/" }) || left.SequenceEqual(new[] { "/keep/", path + "/" }), $"call {call}");
                await FinishAsync(vault, path, call, vault.Manager.DeleteEmptyDirectoryAsync);
                CollectionAssert.AreEqual(new[] { "/keep/" }, await vault.TreeAsync(), $"call {call}");
                CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault), $"call {call}");
                if (!isInterrupted)
                {
                    break;
                }
            }
        }

        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task CreateDirectory_AfterAnInterruptedDeletion_GetsAnEmptyDirectory(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] before = await StoredWithoutEmptyShardsAsync(vault);
            await CreateTreeAsync(vault, "/a");
            await InterruptAfterItLeftTheVaultAsync(vault, "/a");

            await vault.Manager.CreateDirectoryAsync("/a");

            CollectionAssert.AreEqual(new[] { "/a/" }, await vault.TreeAsync());
            await vault.Manager.DeleteDirectoryAsync("/a");
            CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault));
        }

        [TestMethod]
        [DynamicData(nameof(CryptomatorTestVault.Kinds), typeof(CryptomatorTestVault))]
        public async Task Move_OntoTheNameOfAnInterruptedDeletion_FinishesIt(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/b");
            await vault.WriteAsync("/b/f");
            string[] before = await StoredWithoutEmptyShardsAsync(vault);
            await CreateTreeAsync(vault, "/a");
            await InterruptAfterItLeftTheVaultAsync(vault, "/a");

            await vault.Storage.MoveAsync("/b", "/a", overwrite: false);
            await vault.Storage.MoveAsync("/a", "/b", overwrite: false);

            CollectionAssert.AreEqual(new[] { "/b/", "/b/f=0102030405" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await StoredWithoutEmptyShardsAsync(vault));
        }

        /// <summary>
        /// Both kinds of storage with a file written to a short and to a long name, and moved to a short name. A file moved
        /// to a long name is stored as a file &lt;hash&gt;.c9s, which no listing shows: a fault that predates these tests.
        /// </summary>
        public static IEnumerable<object[]> KindsAndFileChanges => CryptomatorTestVault.Kinds.SelectMany(kind => new[]
        {
            kind.Append("write").Append("/a").ToArray(),
            kind.Append("write").Append("/" + LongName).ToArray(),
            kind.Append("move").Append("/a").ToArray(),
        });

        [TestMethod]
        [DynamicData(nameof(KindsAndFileChanges))]
        public async Task File_AtTheNameOfAnInterruptedDeletion_FinishesIt(EnumStorageType type, string change, string path)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] before = await vault.ContentDirectoriesAsync();
            await CreateTreeAsync(vault, path);
            await InterruptAfterItLeftTheVaultAsync(vault, path);

            if (change == "move")
            {
                await vault.WriteAsync("/f");
                await vault.Storage.MoveAsync("/f", path, overwrite: false);
            }
            else if (path.Length > LongName.Length)
            {
                await vault.WriteLongAsync(path);
            }
            else
            {
                await vault.WriteAsync(path);
            }

            CollectionAssert.AreEqual(new[] { path + "=0102030405" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await vault.ContentDirectoriesAsync());
            Assert.IsFalse((await vault.StoredAsync()).Any(stored => stored.EndsWith(".tmp", StringComparison.Ordinal)), "a retired dir.c9r is left");
        }

        /// <summary>Runs a change while every storage call from the given one on fails.</summary>
        /// <returns>Whether the change failed.</returns>
        private static async Task<bool> TryInterruptedAsync(CryptomatorTestVault vault, int call, Func<Task> change)
        {
            vault.FailOn((_, number) => number >= call);
            try
            {
                await change();
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            finally
            {
                vault.StopFailing();
            }
        }

        /// <summary>Brings an interrupted deletion to its end: by deleting again, or by creating the directory anew and deleting that.</summary>
        private static async Task FinishAsync(CryptomatorTestVault vault, string path, int call, Func<string, CancellationToken, Task> delete)
        {
            if (!await vault.Manager.DirectoryExistsAsync(path))
            {
                await vault.Manager.CreateDirectoryAsync(path);
                CollectionAssert.AreEqual(Array.Empty<string>(), await vault.TreeAsync(path), $"call {call}");
            }

            await delete(path, default);
        }
    }
}
