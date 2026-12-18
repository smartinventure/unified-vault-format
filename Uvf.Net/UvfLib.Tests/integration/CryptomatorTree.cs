using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>A tree of entries of every kind in a Cryptomator v8 vault, and ways to interrupt its deletion.</summary>
    internal static class CryptomatorTree
    {
        public static readonly string LongName = new('n', 180);

        /// <summary>The directories in a tree of <see cref="CreateTreeAsync"/>, the top one included.</summary>
        public const int TreeDirectories = 5;

        /// <summary>A directory with a file, a long name of each kind, a nested directory and an empty one.</summary>
        public static async Task CreateTreeAsync(CryptomatorTestVault vault, string path)
        {
            await vault.Manager.CreateDirectoryAsync($"{path}/b/c/{LongName}");
            await vault.Manager.CreateDirectoryAsync($"{path}/e");
            await vault.WriteAsync($"{path}/f");
            await vault.WriteAsync($"{path}/b/g");
            await vault.WriteAsync($"{path}/b/c/{LongName}/h");
            await vault.WriteLongAsync($"{path}/{LongName}");
        }

        /// <summary>
        /// The connection is lost right after a tree of <see cref="CreateTreeAsync"/> left the vault: its directories are
        /// taken out one by one, each by one move, the top one last.
        /// </summary>
        public static async Task InterruptAfterItLeftTheVaultAsync(CryptomatorTestVault vault, string path)
        {
            int moves = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (moves == TreeDirectories)
                {
                    throw new IOException(CryptomatorTestVault.StorageError);
                }

                moves += name == nameof(IStorage.MoveAsync) ? 1 : 0;
            };
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.DeleteDirectoryAsync(path));
            vault.StopFailing();
            Assert.IsFalse(await vault.Manager.DirectoryExistsAsync(path));
        }

        /// <summary>What the storage holds, without the d/XX folders that may stay empty.</summary>
        public static async Task<string[]> StoredWithoutEmptyShardsAsync(CryptomatorTestVault vault)
        {
            string[] stored = await vault.StoredAsync();
            return stored.Where(path => !IsShard(path) || stored.Any(other => other.Length > path.Length && other.StartsWith(path, StringComparison.Ordinal)))
                .ToArray();
        }

        private static bool IsShard(string path) => path.StartsWith("/d/", StringComparison.Ordinal) && path.EndsWith('/') && path.Count(c => c == '/') == 3;
    }
}
