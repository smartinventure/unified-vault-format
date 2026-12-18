using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Deleting a file whose name is shortened: its .c9s folder goes with everything in it, also on storages that delete
    /// only empty folders, and an interrupted deletion can be repeated.
    /// </summary>
    [TestClass]
    public class CryptomatorLongNameDeletionTests
    {
        private static readonly string LongPath = "/" + CryptomatorTree.LongName;

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Delete_LongName_LeavesNothing(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] before = await vault.StoredAsync();
            await vault.WriteAsync(LongPath);

            await vault.Manager.DeleteFileAsync(LongPath);

            CollectionAssert.AreEqual(Array.Empty<string>(), await vault.TreeAsync());
            CollectionAssert.AreEqual(before, await vault.StoredAsync());
            Assert.IsFalse(await vault.Manager.FileExistsAsync(LongPath));
        }

        /// <summary>As Cryptomator, which deletes the .c9s folder of a file with everything in it.</summary>
        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Delete_LongNameWithAnUnknownFileInItsFolder_DeletesItToo(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            string[] before = await vault.StoredAsync();
            await vault.WriteAsync(LongPath);
            string folder = (await vault.StoredAsync()).Single(path => path.EndsWith(".c9s/", StringComparison.Ordinal));
            await vault.CopyStoredFileAsync(folder + "name.c9s", folder + "desktop.ini");

            await vault.Manager.DeleteFileAsync(LongPath);

            CollectionAssert.AreEqual(before, await vault.StoredAsync());
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Delete_LongNameInterruptedAtAnyCall_CanBeRepeated(EnumStorageType type)
        {
            for (int call = 1; ; call++)
            {
                await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
                string[] before = await vault.StoredAsync();
                await vault.WriteAsync(LongPath);

                vault.FailOn((_, number) => number >= call);
                bool isDeleted = await SucceedsAsync(() => vault.Manager.DeleteFileAsync(LongPath));
                vault.StopFailing();

                string[] tree = await vault.TreeAsync();
                Assert.IsTrue(tree.Length == 0 || tree.SequenceEqual(new[] { LongPath + "=0102030405" }), $"call {call}: {string.Join(", ", tree)}");
                if (!isDeleted)
                {
                    await vault.Manager.DeleteFileAsync(LongPath);
                }

                CollectionAssert.AreEqual(before, await vault.StoredAsync(), $"call {call}");
                await vault.WriteAsync(LongPath, [4]);
                CollectionAssert.AreEqual(new[] { LongPath + "=04" }, await vault.TreeAsync(), $"call {call}");
                if (isDeleted)
                {
                    return;
                }
            }
        }

        private static async Task<bool> SucceedsAsync(Func<Task> call)
        {
            try
            {
                await call();
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }
}
