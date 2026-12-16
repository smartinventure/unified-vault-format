using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.integration
{
    /// <summary>A storage that fails is never taken for an empty directory or a missing entry.</summary>
    [TestClass]
    public class UvfStorageErrorTests
    {
        [TestMethod]
        [DataRow("/")]
        [DataRow("/dir")]
        public async Task ListDirectory_StorageError_Throws(string path)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            int calls = await CountAsync(vault, () => vault.Manager.ListDirectoryAsync(path));

            for (int failing = 1; failing <= calls; failing++)
            {
                int current = 0;
                vault.Recorder.BeforeCall = name => ThrowAt(++current, failing);
                await AssertThrowsIOExceptionAsync(() => vault.Manager.ListDirectoryAsync(path));
                current = 0;
                await AssertThrowsIOExceptionAsync(() => Decorator(vault).ReadDirAsync(path));
                vault.Recorder.BeforeCall = null;
            }
        }

        [TestMethod]
        [DataRow("/missing")]
        [DataRow("/missing/inner")]
        [DataRow("/file")]
        public async Task ListDirectory_NoDirectory_Throws(string path)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            await vault.Manager.WriteAllBytesAsync("/file", Content);

            await Assert.ThrowsExceptionAsync<DirectoryNotFoundException>(() => vault.Manager.ListDirectoryAsync(path));
        }

        [TestMethod]
        [DataRow("/dir")]
        [DataRow("/dir/a.txt")]
        [DataRow("/dir/link")]
        [DataRow("/missing")]
        public async Task ExistsChecks_StorageError_Throw(string path)
        {
            await using var vault = await CreateWithDirectoryAsync("/dir");
            await Decorator(vault).CreateSymlinkAsync("/dir/link", "target");
            Func<Task>[] checks =
            {
                () => Decorator(vault).FileExistsAsync(path),
                () => Decorator(vault).DirectoryExistsAsync(path),
                () => Decorator(vault).IsSymlinkAsync(path),
                () => Decorator(vault).TryGetFileInfoAsync(path),
            };

            foreach (Func<Task> check in checks)
            {
                int calls = await CountAsync(vault, check);
                for (int failing = 1; failing <= calls; failing++)
                {
                    int current = 0;
                    vault.Recorder.BeforeCall = name => ThrowAt(++current, failing);
                    await AssertThrowsIOExceptionAsync(check);
                    vault.Recorder.BeforeCall = null;
                }
            }
        }

        private static void ThrowAt(int current, int failing)
        {
            if (current == failing)
            {
                throw new IOException("The storage does not answer.");
            }
        }

        private static async Task<int> CountAsync(RecordedVault vault, Func<Task> operation)
        {
            int calls = 0;
            vault.Recorder.BeforeCall = _ => calls++;
            await operation();
            vault.Recorder.BeforeCall = null;
            Assert.AreNotEqual(0, calls);
            return calls;
        }
    }
}
