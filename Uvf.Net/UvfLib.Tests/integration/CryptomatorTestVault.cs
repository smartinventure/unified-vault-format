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
using UvfLib.Master.Common;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A fresh Cryptomator v8 vault on a LocalStorage in a temp folder or on a MemoryStorage, which deletes only empty
    /// folders as SFTP servers do. The vault sits on a <see cref="RecordingStorageProxy"/>.
    /// </summary>
    internal sealed class CryptomatorTestVault : IAsyncDisposable
    {
        public const string StorageError = "storage error";
        public static readonly byte[] Content = [1, 2, 3, 4, 5];
        public const string TestPassword = "cryptomator-test-pass-123";
        private const string Password = TestPassword;
        private readonly string? _directory;

        private CryptomatorTestVault(VaultManager manager, RecordingStorageProxy recorder, IStorage stored, string? directory)
        {
            Manager = manager;
            Recorder = recorder;
            Stored = stored;
            _directory = directory;
        }

        /// <summary>Both kinds of storage, for a test with DynamicData.</summary>
        public static IEnumerable<object[]> Kinds => [[EnumStorageType.Local], [EnumStorageType.Memory]];

        public VaultManager Manager { get; }

        /// <summary>The decorator of the vault.</summary>
        public IStorage Storage => Manager.EncryptingStorage;

        public RecordingStorageProxy Recorder { get; }

        /// <summary>The storage below the vault, without the proxy.</summary>
        public IStorage Stored { get; }

        public static async Task<CryptomatorTestVault> CreateAsync(EnumStorageType type)
        {
            string? directory = null;
            IStorage stored;
            if (type == EnumStorageType.Memory)
            {
                stored = new MemoryStorage();
                await stored.InitializeAsync("memory://", "/");
            }
            else
            {
                directory = Path.Combine(Path.GetTempPath(), $"uvf-cryptomator-{Guid.NewGuid():N}");
                Directory.CreateDirectory(directory);
                stored = await StorageFactory.CreateInitializedLocalStorageAsync(directory);
            }

            IStorage recorded = RecordingStorageProxy.Wrap(stored, out var recorder);
            VaultManager manager = await VaultManager.CreateCryptomatorVaultAsync(
                recorded, Password.ToCharArray(), VaultManager.StorageRoot, ownsStorage: true);
            return new CryptomatorTestVault(manager, recorder, stored, directory);
        }

        /// <summary>Writes a file through a handle: MemoryStorage loses what is written through the stream of a new file.</summary>
        public async Task WriteAsync(string path, byte[]? data = null)
        {
            data ??= Content;
            IntPtr handle = await Storage.OpenAsync(path, OpenFlags.Create | OpenFlags.ReadWrite | OpenFlags.Truncate);
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await Storage.WriteAsync(path, handle, 0, data.Length, pin.AddrOfPinnedObject());
            }
            finally
            {
                pin.Free();
                await Storage.CloseAsync(path, handle);
            }
        }

        /// <summary>Reads a file through a stream.</summary>
        public Task<byte[]> ReadAsync(string path) => Manager.ReadAllBytesAsync(path);

        /// <summary>Reads a whole file through a handle.</summary>
        public async Task<byte[]> ReadHandleAsync(string path)
        {
            long size = (await Storage.GetFileInfoAsync(path)).Size;
            byte[] buffer = new byte[size + 16];
            IntPtr handle = await Storage.OpenAsync(path, OpenFlags.ReadOnly);
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int read = await Storage.ReadAsync(path, handle, 0, buffer.Length, pin.AddrOfPinnedObject());
                return buffer[..read];
            }
            finally
            {
                pin.Free();
                await Storage.CloseAsync(path, handle);
            }
        }

        /// <summary>Writes a file with a long name through a stream, the other way to write a file.</summary>
        public Task WriteLongAsync(string path, byte[]? data = null) => Manager.WriteAllBytesAsync(path, data ?? Content);

        /// <summary>
        /// Every entry below the path through the library: "/dir/", "/file=0102". Fails if the exists checks disagree with
        /// the listing.
        /// </summary>
        public async Task<string[]> TreeAsync(string path = "/")
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            await ReadTreeAsync(path, found);
            return found.ToArray();
        }

        /// <summary>Every file and folder in the storage below the vault, folders with a slash at the end.</summary>
        public async Task<string[]> StoredAsync()
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            await ReadStoredAsync("/", found);
            return found.ToArray();
        }

        /// <summary>The d/XX/YYYY folders.</summary>
        public async Task<string[]> ContentDirectoriesAsync()
            => (await StoredAsync())
                .Where(path => path.StartsWith("/d/", StringComparison.Ordinal) && path.EndsWith('/') && path.Count(c => c == '/') == 4).ToArray();

        /// <summary>The content directory that a directory created now gets.</summary>
        public async Task<string> CreateDirectoryAsync(string path)
        {
            string[] before = await ContentDirectoriesAsync();
            await Manager.CreateDirectoryAsync(path);
            return (await ContentDirectoriesAsync()).Except(before).Single().TrimEnd('/');
        }

        /// <summary>Creates one directory; returns its folder with the dir.c9r and its content directory in the storage.</summary>
        public async Task<(string Folder, string Content)> CreateDirectoryFoldersAsync(string path)
        {
            string[] before = await StoredAsync();
            await Manager.CreateDirectoryAsync(path);
            string[] added = (await StoredAsync()).Except(before).ToArray();
            string dirFile = added.Single(item => item.EndsWith("/dir.c9r", StringComparison.Ordinal));
            string content = added.Single(item => item.StartsWith("/d/", StringComparison.Ordinal) && item.EndsWith('/') && item.Count(c => c == '/') == 4);
            return (dirFile[..dirFile.LastIndexOf('/')], content.TrimEnd('/'));
        }

        /// <summary>Copies a file of the storage, as a sync service may do.</summary>
        public async Task CopyStoredFileAsync(string from, string to)
            => await StorageFileContent.WriteAsync(Stored, to, await StorageFileContent.ReadAsync(Stored, from));

        /// <summary>Copies a folder of the storage with the files in it, as a sync service may do.</summary>
        public async Task CopyStoredFolderAsync(string from, string to)
        {
            await Stored.CreateDirectoryAsync(to);
            foreach (FileObject item in await Stored.ReadDirAsync(from))
            {
                string name = Path.GetFileName(item.Filename);
                byte[] content = await StorageFileContent.ReadAsync(Stored, $"{from}/{name}");
                await StorageFileContent.WriteAsync(Stored, $"{to}/{name}", content);
            }
        }

        /// <summary>Lets calls of the storage fail; the predicate gets the member and the number of the call, from 1.</summary>
        public void FailOn(Func<string, int, bool> fails)
        {
            int calls = 0;
            Recorder.BeforeCall = name =>
            {
                if (fails(name, ++calls))
                {
                    throw new IOException(StorageError);
                }
            };
        }

        public void StopFailing() => Recorder.BeforeCall = null;

        public async ValueTask DisposeAsync()
        {
            Manager.Dispose();
            if (_directory is not null)
            {
                try
                {
                    Directory.Delete(_directory, recursive: true);
                }
                catch (IOException)
                {
                    // A handle the OS has not released yet only leaves a temp folder behind.
                }
            }

            await Task.CompletedTask;
        }

        private async Task ReadTreeAsync(string directory, SortedSet<string> found)
        {
            foreach (FileObject entry in await Manager.ListDirectoryAsync(directory))
            {
                string path = directory == "/" ? "/" + entry.Filename : directory + "/" + entry.Filename;
                Assert.AreEqual(path, entry.VirtualPath, "the listed path");
                Assert.AreEqual(entry.IsDirectory, await Manager.DirectoryExistsAsync(path), path);
                Assert.AreEqual(!entry.IsDirectory, await Manager.FileExistsAsync(path), path);
                if (entry.IsDirectory)
                {
                    found.Add(path + "/");
                    await ReadTreeAsync(path, found);
                }
                else
                {
                    found.Add($"{path}={Convert.ToHexString(await ReadAsync(path))}");
                }
            }
        }

        private async Task ReadStoredAsync(string folder, SortedSet<string> found)
        {
            foreach (FileObject item in await Stored.ReadDirAsync(folder))
            {
                // MemoryStorage lists a file it created by its whole path.
                string name = Path.GetFileName(item.Filename);
                string path = folder == "/" ? "/" + name : folder + "/" + name;
                found.Add(item.IsDirectory ? path + "/" : path);
                if (item.IsDirectory)
                {
                    await ReadStoredAsync(path, found);
                }
            }
        }
    }
}
