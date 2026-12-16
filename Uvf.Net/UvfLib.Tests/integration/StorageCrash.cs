using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>Interrupts an operation before each of the changes it makes in the storage, one after the other.</summary>
    internal static class StorageCrash
    {
        private const int MaxChanges = 200;

        private static readonly string[] Changes =
        {
            nameof(IStorage.OpenAsync), nameof(IStorage.WriteAsync), nameof(IStorage.CreateDirectoryAsync),
            nameof(IStorage.DeleteAsync), nameof(IStorage.DeleteDirectoryAsync), nameof(IStorage.MoveAsync),
        };

        /// <summary>Repeats the test with an empty vault until the operation makes fewer changes than the one to fail.</summary>
        /// <param name="staysDown">Whether all later calls fail, too, as after a crash. Otherwise only that one fails.</param>
        /// <param name="prepare">Fills the empty vault.</param>
        /// <param name="operation">The operation to interrupt.</param>
        /// <param name="check">Looks at the vault after the interruption. Gets the number of the change that failed.</param>
        public static async Task AtEveryChangeAsync(
            bool staysDown, Func<RecordedVault, Task> prepare, Func<RecordedVault, Task> operation, Func<RecordedVault, string, Task> check)
        {
            // Creating a vault takes long, so one is used for all rounds.
            await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
            string[] empty = vault.PhysicalFiles().Concat(vault.PhysicalFolders()).ToArray();
            for (int failing = 1; failing < MaxChanges; failing++)
            {
                await prepare(vault);

                Func<string?> failedCall = InterruptAt(vault, failing, staysDown);
                try
                {
                    await operation(vault);
                }
                catch (Exception ex) when (ex is IOException)
                {
                    Assert.IsNotNull(failedCall(), $"Failed without an interruption: {ex}");
                }

                vault.Recorder.BeforeCall = null;
                if (failedCall() is not { } call)
                {
                    Assert.AreNotEqual(1, failing, "The operation changed nothing.");
                    return;
                }

                await check(vault, $"change {failing}: {call}");
                Restore(vault, empty);
            }

            Assert.Fail("The operation does not end.");
        }

        private static void Restore(RecordedVault vault, string[] empty)
        {
            foreach (string file in vault.PhysicalFiles().Except(empty))
            {
                File.Delete(file);
            }

            foreach (string folder in vault.PhysicalFolders().Except(empty).OrderByDescending(path => path.Length))
            {
                Directory.Delete(folder);
            }
        }

        /// <returns>Tells which call failed; null if none did so far.</returns>
        private static Func<string?> InterruptAt(RecordedVault vault, int failing, bool staysDown)
        {
            string? failed = null;
            int changes = 0;
            vault.Recorder.BeforeCall = name =>
            {
                if (name == nameof(IStorage.CloseAsync))
                {
                    return; // the system closes the files of a process that crashed
                }

                if (failed is not null && staysDown)
                {
                    throw new IOException("There is no connection.");
                }

                if (Changes.Contains(name) && ++changes == failing)
                {
                    failed = name;
                    throw new IOException("The operation was interrupted.");
                }
            };
            return () => failed;
        }
    }
}
