using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>Compares what is stored below a UVF vault, and lets storage operations fail.</summary>
    internal static class StoredEntries
    {
        private const string StorageError = "The storage does not answer.";

        public static readonly string[] Lookups =
        {
            nameof(IStorage.FileExistsAsync), nameof(IStorage.DirectoryExistsAsync), nameof(IStorage.GetFileInfoAsync),
            nameof(IStorage.TryGetFileInfoAsync), nameof(IStorage.ReadDirAsync),
        };

        public static readonly byte[] Content = { 1, 2, 3, 4, 5 };

        public static async Task<RecordedVault> CreateWithDirectoryAsync(string path)
        {
            RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            await vault.Manager.CreateDirectoryAsync(path);
            await vault.Manager.WriteAllBytesAsync(path + "/a.txt", Content);
            return vault;
        }

        public static UvfStorageDecorator Decorator(RecordedVault vault) => (UvfStorageDecorator)vault.Manager.EncryptingStorage;

        /// <summary>Lets calls of the operations fail; the predicate gets the number of the call, from 1.</summary>
        public static void FailOn(RecordedVault vault, string[] operations, Func<int, bool> fails)
        {
            int calls = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (operations.Contains(name) && fails(++calls))
                {
                    throw new IOException(StorageError);
                }
            };
        }

        /// <summary>Like ThrowsException, but also accepts a derived type.</summary>
        public static async Task AssertThrowsIOExceptionAsync(Func<Task> operation)
        {
            try
            {
                await operation();
            }
            catch (IOException)
            {
                return;
            }

            Assert.Fail("No exception.");
        }

        public static bool IsContent(string path) => Path.GetFileName(path) is not ("dir.uvf" or "vault.uvf" or "symlink.uvf");

        /// <summary>The dir.uvf in the folder with the encrypted name; the other copy is in the content directory.</summary>
        public static string ReferenceDirUvf(RecordedVault vault) => vault.PhysicalFiles().Single(
            path => Path.GetFileName(path) == "dir.uvf" && Path.GetDirectoryName(path)!.EndsWith(".uvf", StringComparison.Ordinal));

        /// <summary>Every file with its content, and every folder, also an empty one, with a slash at the end.</summary>
        public static SortedSet<string> Snapshot(RecordedVault vault) => new(
            vault.PhysicalFiles().Select(path => $"{path} {Convert.ToHexString(File.ReadAllBytes(path))}")
                .Concat(vault.PhysicalFolders().Select(path => path + "/")),
            StringComparer.Ordinal);

        public static void AssertUnchanged(SortedSet<string> before, RecordedVault vault, bool ignoreEmptyShards = false)
        {
            var empty = vault.PhysicalFolders()
                .Where(path => ignoreEmptyShards && Path.GetFileName(path).Length == 2 && !Directory.EnumerateFileSystemEntries(path).Any())
                .Select(path => path + "/");
            CollectionAssert.AreEqual(before.ToArray(), Snapshot(vault).Except(empty).ToArray());
        }
    }
}
