using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>What the tests about waiting have in common: a file that several handles use, and how long is too long.</summary>
    internal static class FileTurnScene
    {
        public const int Block = 32740;
        public const string OtherPath = "/other.bin";
        public static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);
        public static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(200);

        public static byte[] Filled(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

        public static async Task<SharedVault> CreateAsync(TestVaultFormat format, int blocks = 4)
        {
            SharedVault vault = await SharedVault.CreateAsync(format, TestStorageKind.Numbered);
            await vault.Manager.WriteAllBytesAsync(SharedVault.FilePath, Filled(blocks * Block, 9));
            return vault;
        }

        /// <summary>Opens a handle and reads a byte of the last block, so that its stream exists.</summary>
        public static async Task<IntPtr> OpenReaderAsync(SharedVault vault)
        {
            IntPtr reader = await vault.OpenAsync(OpenFlags.ReadOnly);
            await vault.ReadAsync(reader, (4 * Block) - 1, 1);
            return reader;
        }

        public static async Task AssertWaitsAsync(Task task) =>
            Assert.AreNotSame(task, await Task.WhenAny(task, Task.Delay(Moment)), "the call did not wait");
    }
}
