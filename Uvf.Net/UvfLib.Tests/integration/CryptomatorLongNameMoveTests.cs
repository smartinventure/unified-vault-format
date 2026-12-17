using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Moving files and directories between short and long (shortened) names in a Cryptomator v8 vault: the result is
    /// stored as Cryptomator writes it, so the entry stays visible.
    /// </summary>
    [TestClass]
    public class CryptomatorLongNameMoveTests
    {
        private const string Short = "/s";
        private static readonly string Long = "/" + CryptomatorTree.LongName;
        private static readonly string OtherLong = "/" + new string('o', 180);

        /// <summary>Both kinds of storage, each with short to long, long to short and long to long.</summary>
        public static IEnumerable<object[]> Moves =>
            from object[] kind in CryptomatorTestVault.Kinds
            from string[] move in new[] { new[] { Short, Long }, new[] { Long, Short }, new[] { Long, OtherLong } }
            select new object[] { kind[0], move[0], move[1] };

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public async Task MoveFile_BetweenShortAndLongNames_StaysVisible(EnumStorageType type, string from, string to)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteAsync(from);

            await vault.Manager.MoveAsync(from, to, overwrite: false);

            CollectionAssert.AreEqual(new[] { to + "=0102030405" }, await vault.TreeAsync());
            CollectionAssert.AreEqual(CryptomatorTestVault.Content, await vault.ReadHandleAsync(to));
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public async Task MoveFile_OverAnExistingFile_ReplacesIt(EnumStorageType type, string from, string to)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteAsync(from);
            await vault.WriteAsync(to, [8, 8]);

            await vault.Manager.MoveAsync(from, to, overwrite: true);

            CollectionAssert.AreEqual(new[] { to + "=0102030405" }, await vault.TreeAsync());
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public async Task MoveDirectory_BetweenShortAndLongNames_StaysVisible(EnumStorageType type, string from, string to)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync(from);
            await vault.WriteAsync(from + "/f");

            await vault.Manager.MoveAsync(from, to, overwrite: false);

            CollectionAssert.AreEqual(new[] { to + "/", to + "/f=0102030405" }, await vault.TreeAsync());
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        /// <summary>
        /// A handle that is open while its file moves to a long name or back writes into the moved file. On a MemoryStorage
        /// every handle has a copy of its own that reaches the file only at its path when it is closed, so only Local is
        /// checked for that.
        /// </summary>
        [TestMethod]
        [DynamicData(nameof(Moves))]
        public async Task MoveFile_WhileOpen_HandleWritesIntoTheMovedFile(EnumStorageType type, string from, string to)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.WriteAsync(from);
            IntPtr handle = await vault.Storage.OpenAsync(from, OpenFlags.ReadWrite);

            await vault.Manager.MoveAsync(from, to, overwrite: false);
            byte[] written = [6, 6];
            GCHandle pin = GCHandle.Alloc(written, GCHandleType.Pinned);
            try
            {
                await vault.Storage.WriteAsync(from, handle, 0, written.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
                await vault.Storage.CloseAsync(from, handle);
            }

            string expected = type == EnumStorageType.Local ? "=0606030405" : "=0102030405";
            CollectionAssert.AreEqual(new[] { to + expected }, await vault.TreeAsync());
            await CryptomatorLayout.AssertAsCryptomatorWritesAsync(vault);
        }

        [TestMethod]
        [DynamicData(nameof(Moves))]
        public async Task MoveFile_InterruptedAtAnyCall_FileIsAtOneOfTheNames(EnumStorageType type, string from, string to)
        {
            for (int call = 1; ; call++)
            {
                await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
                await vault.WriteAsync(from);

                vault.FailOn((_, number) => number >= call);
                bool isMoved = await SucceedsAsync(() => vault.Manager.MoveAsync(from, to, overwrite: false));
                vault.StopFailing();

                string[] tree = await vault.TreeAsync();
                Assert.AreEqual(1, tree.Length, $"call {call}: {string.Join(", ", tree)}");
                Assert.IsTrue(tree[0] == from + "=0102030405" || tree[0] == to + "=0102030405", $"call {call}: {tree[0]}");
                if (!isMoved && tree[0].StartsWith(from + "=", StringComparison.Ordinal))
                {
                    await vault.Manager.MoveAsync(from, to, overwrite: false);
                }

                string[] moved = await vault.TreeAsync();
                CollectionAssert.AreEqual(new[] { to + "=0102030405" }, moved, $"call {call}: {string.Join(", ", moved)}");
                await vault.WriteAsync(from, [4]);
                CollectionAssert.AreEqual(new[] { from + "=04", to + "=0102030405" }.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
                    await vault.TreeAsync(), $"call {call}: the old name can be used again");
                if (isMoved)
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
