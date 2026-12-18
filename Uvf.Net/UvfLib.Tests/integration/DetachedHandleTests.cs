using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Connectors;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A handle stays open while its file is deleted, or replaced by a move, and a new file gets the path. Whatever the old
    /// handle does afterwards never reaches the new file: on a LocalStorage it works on the old file as on POSIX, which
    /// the path no longer leads to; elsewhere it fails, or stays in the handle.
    /// </summary>
    [TestClass]
    public class DetachedHandleTests
    {
        private const string Password = "detached-handle-pass-123";
        private const string FilePath = "/f.bin";
        private const string OtherPath = "/g.bin";
        private static readonly byte[] Old = [9, 9, 9, 9, 9, 9, 9, 9];
        private static readonly byte[] New = [1, 2, 3, 4, 5];

        public static IEnumerable<object[]> Kinds =>
            from TestVaultFormat format in new[] { TestVaultFormat.Uvf, TestVaultFormat.Cryptomator }
            from string storage in new[] { "Local", "Memory", "Numbered" }
            select new object[] { format, storage };

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task Delete_WhileOpen_OldHandleNeverReachesTheNewFile(TestVaultFormat format, string storage)
        {
            await using Vault vault = await Vault.CreateAsync(format, storage);
            IntPtr old = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);
            await vault.Storage.FlushToDiskAsync(FilePath, old);

            await vault.Manager.DeleteFileAsync(FilePath);
            await vault.Manager.WriteAllBytesAsync(FilePath, New);

            await TryAsync(() => WriteAsync(vault, old, Old));
            await TryAsync(() => vault.Storage.FlushToDiskAsync(FilePath, old));
            CollectionAssert.AreEqual(New, await vault.Manager.ReadAllBytesAsync(FilePath), "while the old handle is open");
            await TryAsync(() => vault.Storage.CloseAsync(FilePath, old));
            CollectionAssert.AreEqual(New, await vault.Manager.ReadAllBytesAsync(FilePath), "after it was closed");
        }

        [TestMethod]
        [DynamicData(nameof(Kinds))]
        public async Task ReplaceByMove_WhileOpen_OldHandleNeverReachesTheNewFile(TestVaultFormat format, string storage)
        {
            await using Vault vault = await Vault.CreateAsync(format, storage);
            IntPtr old = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);
            await vault.Storage.FlushToDiskAsync(FilePath, old);
            await vault.Manager.WriteAllBytesAsync(OtherPath, New);
            if (OperatingSystem.IsWindows() && storage == "Local")
            {
                // Windows does not replace an open file, so there is no new file that the old handle could reach.
                await RefusedReplacement.AssertChangesNothingAsync(
                    vault.Manager,
                    vault.DirectoryPath!,
                    OtherPath,
                    FilePath,
                    async () =>
                    {
                        await WriteAsync(vault, old, New);
                        await vault.Storage.CloseAsync(FilePath, old);
                    },
                    New.Concat(Old.Skip(New.Length)).ToArray());
                return;
            }

            await vault.Manager.MoveAsync(OtherPath, FilePath, overwrite: true);

            await TryAsync(() => WriteAsync(vault, old, Old));
            await TryAsync(() => vault.Storage.CloseAsync(FilePath, old));
            CollectionAssert.AreEqual(New, await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        /// <summary>As POSIX: what is written to a deleted file stays readable through its handle, where the storage allows.</summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Delete_WhileOpenOnLocal_HandleKeepsWorkingOnTheDeletedFile(TestVaultFormat format)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Local");
            IntPtr old = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);

            await vault.Manager.DeleteFileAsync(FilePath);
            await WriteAsync(vault, old, New);

            CollectionAssert.AreEqual(New.Concat(Old.Skip(New.Length)).ToArray(), await ReadAsync(vault, old, Old.Length));
            await vault.Storage.CloseAsync(FilePath, old);
            Assert.IsFalse(await vault.Manager.FileExistsAsync(FilePath));
        }

        /// <summary>A storage whose handles are numbers may write by path, so the vault sends nothing for a deleted file.</summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Delete_WhileOpenOnNumberedHandles_WritesFail(TestVaultFormat format)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Numbered");
            IntPtr old = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);
            await vault.Storage.FlushToDiskAsync(FilePath, old);

            await vault.Manager.DeleteFileAsync(FilePath);

            await Assert.ThrowsExceptionAsync<IOException>(() => WriteAsync(vault, old, New));
            await vault.Storage.CloseAsync(FilePath, old);
            Assert.IsFalse(await vault.Manager.FileExistsAsync(FilePath));
        }

        /// <summary>What a handle of a deleted file still held is given up, but never silently: closing reports it.</summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Delete_WhileOpenOnNumberedHandlesWithUnsavedWrites_CloseReportsTheLoss(TestVaultFormat format)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Numbered");
            IntPtr old = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old);

            await vault.Manager.DeleteFileAsync(FilePath);

            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Storage.CloseAsync(FilePath, old));
            Assert.IsFalse(await vault.Manager.FileExistsAsync(FilePath));
        }

        /// <summary>
        /// A deletion fails and so does the check whether it took effect: the file may still be there, so its handle keeps
        /// writing, and nothing it was told it wrote is lost.
        /// </summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Delete_FailsAndSoDoesTheExistsCheck_HandleKeepsWritingTheFile(TestVaultFormat format)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Numbered");
            IntPtr handle = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, handle, Old);

            vault.Numbered!.LosesConnectionOnDelete = true;
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.DeleteFileAsync(FilePath));
            vault.Numbered.LosesConnectionOnDelete = false;

            await WriteAsync(vault, handle, New);
            await vault.Storage.CloseAsync(FilePath, handle);
            CollectionAssert.AreEqual(New.Concat(Old.Skip(New.Length)).ToArray(), await vault.Manager.ReadAllBytesAsync(FilePath));
        }

        /// <summary>
        /// A deletion fails and so does the exists check, which leaves the file uncertain. What the vault does at the path
        /// next ends the doubt: after a deletion that works and a new file there, the old handle never reaches that file.
        /// </summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf, "delete")]
        [DataRow(TestVaultFormat.Cryptomator, "delete")]
        [DataRow(TestVaultFormat.Uvf, "replace")]
        [DataRow(TestVaultFormat.Cryptomator, "replace")]
        [DataRow(TestVaultFormat.Uvf, "directory")]
        [DataRow(TestVaultFormat.Cryptomator, "directory")]
        public async Task Delete_UncertainThenGoneForSure_OldHandleNeverReachesTheNewFile(TestVaultFormat format, string next)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Numbered");
            string path = next == "directory" ? "/d" + FilePath : FilePath;
            if (next == "directory")
            {
                await vault.Manager.CreateDirectoryAsync("/d");
            }

            IntPtr old = await vault.Storage.OpenAsync(path, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, old, Old, path);
            await vault.Storage.FlushToDiskAsync(path, old);
            vault.Numbered!.LosesConnectionOnDelete = true;
            await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.DeleteFileAsync(path));
            vault.Numbered.LosesConnectionOnDelete = false;

            switch (next)
            {
                case "delete":
                    await vault.Manager.DeleteFileAsync(path);
                    await vault.Manager.WriteAllBytesAsync(path, New);
                    break;
                case "replace":
                    await vault.Manager.WriteAllBytesAsync(OtherPath, New);
                    await vault.Manager.MoveAsync(OtherPath, path, overwrite: true);
                    break;
                default:
                    await vault.Manager.DeleteDirectoryAsync("/d");
                    await vault.Manager.CreateDirectoryAsync("/d");
                    await vault.Manager.WriteAllBytesAsync(path, New);
                    break;
            }

            await TryAsync(() => WriteAsync(vault, old, Old, path));
            await TryAsync(() => vault.Storage.FlushToDiskAsync(path, old));
            CollectionAssert.AreEqual(New, await vault.Manager.ReadAllBytesAsync(path), "while the old handle is open");
            await TryAsync(() => vault.Storage.CloseAsync(path, old));
            CollectionAssert.AreEqual(New, await vault.Manager.ReadAllBytesAsync(path), "after it was closed");
        }

        /// <summary>
        /// Refusing the writes of deleted files does not touch a file that was only moved: what the old handle writes
        /// reaches the moved file (the MemoryStorage below the numbered handles lets them follow it since StorageLib 2.3.1).
        /// </summary>
        [TestMethod]
        [DataRow(TestVaultFormat.Uvf)]
        [DataRow(TestVaultFormat.Cryptomator)]
        public async Task Move_WhileOpenOnNumberedHandles_WritesReachTheMovedFile(TestVaultFormat format)
        {
            await using Vault vault = await Vault.CreateAsync(format, "Numbered");
            IntPtr handle = await vault.Storage.OpenAsync(FilePath, OpenFlags.Create | OpenFlags.ReadWrite);
            await WriteAsync(vault, handle, Old);
            await vault.Storage.FlushToDiskAsync(FilePath, handle);

            await vault.Manager.MoveAsync(FilePath, OtherPath, overwrite: false);

            await WriteAsync(vault, handle, New);
            await vault.Storage.FlushToDiskAsync(FilePath, handle);
            await vault.Storage.CloseAsync(FilePath, handle);
            CollectionAssert.AreEqual(New.Concat(Old.Skip(New.Length)).ToArray(), await vault.Manager.ReadAllBytesAsync(OtherPath));
            Assert.IsFalse(await vault.Manager.FileExistsAsync(FilePath));
        }

        private static async Task WriteAsync(Vault vault, IntPtr handle, byte[] data, string path = FilePath)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await vault.Storage.WriteAsync(path, handle, 0, data.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
            }
        }

        private static async Task<byte[]> ReadAsync(Vault vault, IntPtr handle, int count)
        {
            byte[] buffer = new byte[count];
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int read = await vault.Storage.ReadAsync(FilePath, handle, 0, count, pin.AddrOfPinnedObject());
                return buffer[..read];
            }
            finally
            {
                pin.Free();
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

        private sealed class Vault : IAsyncDisposable
        {
            private Vault(VaultManager manager, string? directory, NumberedHandleStorage? numbered)
            {
                Manager = manager;
                DirectoryPath = directory;
                Numbered = numbered;
            }

            public VaultManager Manager { get; }

            /// <summary>The folder with the vault, or null if it is not on the disk.</summary>
            public string? DirectoryPath { get; }

            /// <summary>The storage of the kind "Numbered", else null.</summary>
            public NumberedHandleStorage? Numbered { get; }

            public IStorage Storage => Manager.EncryptingStorage;

            public static async Task<Vault> CreateAsync(TestVaultFormat format, string kind)
            {
                string? directory = null;
                IStorage storage;
                if (kind == "Local")
                {
                    directory = Path.Combine(Path.GetTempPath(), $"uvf-detached-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(directory);
                    storage = await StorageFactory.CreateInitializedLocalStorageAsync(directory);
                }
                else
                {
                    storage = kind == "Memory" ? new MemoryStorage() : new NumberedHandleStorage();
                    await storage.InitializeAsync("memory://", "/");
                }

                char[] password = Password.ToCharArray();
                VaultManager manager = format == TestVaultFormat.Cryptomator
                    ? await VaultManager.CreateCryptomatorVaultAsync(storage, password, VaultManager.StorageRoot, ownsStorage: true)
                    : await VaultManager.CreateUvfVaultAsync(storage, password, VaultManager.StorageRoot, null, ownsStorage: true);
                return new Vault(manager, directory, storage as NumberedHandleStorage);
            }

            public async ValueTask DisposeAsync()
            {
                Manager.Dispose();
                if (DirectoryPath is not null)
                {
                    try
                    {
                        Directory.Delete(DirectoryPath, recursive: true);
                    }
                    catch (IOException)
                    {
                        // A handle the OS has not released yet only leaves a temp folder behind.
                    }
                }

                await Task.CompletedTask;
            }
        }
    }
}
