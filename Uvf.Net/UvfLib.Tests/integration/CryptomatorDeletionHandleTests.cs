using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Deleting a Cryptomator v8 directory while a file in it is open: a handle on a deleted file never writes into a new
    /// file of the same name, and a write in progress is not cut off by the deletion.
    /// </summary>
    [TestClass]
    public class CryptomatorDeletionHandleTests
    {
        private static readonly byte[] Old = [9, 9, 9, 9, 9, 9, 9, 9];

        public static IEnumerable<object[]> Kinds => CryptomatorTestVault.Kinds;

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task DeleteDirectory_InterruptedAfterAnOpenFileWent_NewFileGetsNothingOfTheOldHandle(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            IntPtr old = await vault.Storage.OpenAsync("/a/f", OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);

            // The connection is lost when the directory would leave the vault, after its file is gone.
            vault.FailOn((name, _) => name == nameof(IStorage.MoveAsync));
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.DeleteDirectoryAsync("/a"));
            vault.StopFailing();
            CollectionAssert.AreEqual(new[] { "/a/" }, await vault.TreeAsync());

            IntPtr created = await vault.Storage.OpenAsync("/a/f", OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, created, CryptomatorTestVault.Content);
            await TryAsync(() => WriteAsync(vault, old, Old));
            await vault.Storage.CloseAsync("/a/f", created);
            byte[] seen = await ReadThroughAHandleAsync(vault);
            await TryAsync(() => vault.Storage.CloseAsync("/a/f", old));

            CollectionAssert.AreEqual(CryptomatorTestVault.Content, seen, "while the old handle is open");
            if (type != EnumStorageType.Memory)
            {
                // A MemoryStorage handle (StorageLib 2.2.1) writes its whole copy back to whatever file has its path when
                // it is written or closed, also after that file was deleted and created anew. No vault can stop that.
                CollectionAssert.AreEqual(new[] { "/a/", "/a/f=0102030405" }, await vault.TreeAsync());
            }
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task DeleteDirectory_WhileAWriteIsInProgress_ThrowsAndKeepsTheFile(EnumStorageType type)
        {
            await using CryptomatorTestVault vault = await CryptomatorTestVault.CreateAsync(type);
            await vault.Manager.CreateDirectoryAsync("/a");
            IntPtr handle = await vault.Storage.OpenAsync("/a/f", OpenFlags.Create | OpenFlags.ReadWrite);
            var gate = new StorageGate(vault.Recorder, nameof(IStorage.WriteAsync));
            Task write = Task.Run(async () =>
            {
                await WriteAsync(vault, handle, Old);
                await vault.Storage.FlushAsync("/a/f", handle);
            });
            await gate.Reached;

            Task delete = Task.Run(() => vault.Manager.DeleteDirectoryAsync("/a"));
            bool isDeleteFinished = await Task.WhenAny(delete, Task.Delay(1000)) == delete;
            gate.Open();
            await write;
            await vault.Storage.CloseAsync("/a/f", handle);

            Assert.IsTrue(isDeleteFinished, "the deletion waited for the write");
            await Assert.ThrowsExceptionAsync<IOException>(() => delete);
            CollectionAssert.AreEqual(new[] { "/a/", "/a/f=" + Convert.ToHexString(Old) }, await vault.TreeAsync());
            await vault.Manager.DeleteDirectoryAsync("/a");
            CollectionAssert.AreEqual(Array.Empty<string>(), await vault.TreeAsync());
        }

        private static async Task WriteAsync(CryptomatorTestVault vault, IntPtr handle, byte[] data)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await vault.Storage.WriteAsync("/a/f", handle, 0, data.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
            }
        }

        private static async Task<byte[]> ReadThroughAHandleAsync(CryptomatorTestVault vault)
        {
            byte[] buffer = new byte[64];
            IntPtr handle = await vault.Storage.OpenAsync("/a/f", OpenFlags.ReadOnly);
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int read = await vault.Storage.ReadAsync("/a/f", handle, 0, buffer.Length, pin.AddrOfPinnedObject());
                return buffer[..read];
            }
            finally
            {
                pin.Free();
                await vault.Storage.CloseAsync("/a/f", handle);
            }
        }

        /// <summary>A handle on a deleted file may fail; it must only not hit another file.</summary>
        private static async Task TryAsync(Func<Task> call)
        {
            try
            {
                await call();
            }
            catch (IOException)
            {
            }
        }
    }
}
