using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using StorageLib.Abstractions;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A vault for tests with several handles on one file: directly on a LocalStorage, whose handles give streams, or on
    /// the recording proxy, whose handles are only numbers for the vault.
    /// </summary>
    internal sealed class SharedVault : IAsyncDisposable
    {
        public const string FilePath = "/shared.bin";
        private const string Password = "shared-vault-pass-123";
        private readonly RecordedVault? _recorded;
        private readonly string? _directory;

        private SharedVault(VaultManager manager, RecordedVault? recorded, string? directory)
        {
            Manager = manager;
            _recorded = recorded;
            _directory = directory;
        }

        /// <summary>Both formats on both kinds of storage, for a test with DynamicData.</summary>
        public static IEnumerable<object[]> Kinds =>
        [
            [TestVaultFormat.Uvf, TestStorageKind.Local],
            [TestVaultFormat.Uvf, TestStorageKind.Numbered],
            [TestVaultFormat.Cryptomator, TestStorageKind.Local],
            [TestVaultFormat.Cryptomator, TestStorageKind.Numbered],
        ];

        public VaultManager Manager { get; }

        public IStorage Storage => Manager.EncryptingStorage;

        /// <summary>The proxy; only with numbered handles.</summary>
        public RecordingStorageProxy Recorder => _recorded!.Recorder;

        public static async Task<SharedVault> CreateAsync(TestVaultFormat format, TestStorageKind kind)
        {
            if (kind == TestStorageKind.Numbered)
            {
                RecordedVault recorded = await RecordedVault.CreateAsync(format);
                return new SharedVault(recorded.Manager, recorded, null);
            }

            string directory = Path.Combine(Path.GetTempPath(), $"uvf-shared-{format}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            IStorage storage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(directory);
            char[] password = Password.ToCharArray();
            VaultManager manager = format == TestVaultFormat.Cryptomator
                ? await VaultManager.CreateCryptomatorVaultAsync(storage, password, VaultManager.StorageRoot, ownsStorage: true)
                : await VaultManager.CreateUvfVaultAsync(storage, password, VaultManager.StorageRoot, null, ownsStorage: true);
            return new SharedVault(manager, null, directory);
        }

        public Task<IntPtr> OpenAsync(OpenFlags flags = OpenFlags.ReadWrite | OpenFlags.Create, CancellationToken token = default) =>
            Storage.OpenAsync(FilePath, flags, token);

        public Task CloseAsync(IntPtr handle) => Storage.CloseAsync(FilePath, handle);

        public Task FlushAsync(IntPtr handle) => Storage.FlushToDiskAsync(FilePath, handle);

        public async Task WriteAsync(IntPtr handle, long offset, byte[] data, CancellationToken token = default)
        {
            GCHandle pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                await Storage.WriteAsync(FilePath, handle, offset, data.Length, pin.AddrOfPinnedObject(), token);
            }
            finally
            {
                pin.Free();
            }
        }

        public async Task<byte[]> ReadAsync(IntPtr handle, long offset, int count, CancellationToken token = default)
        {
            byte[] buffer = new byte[count];
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                int read = await Storage.ReadAsync(FilePath, handle, offset, count, pin.AddrOfPinnedObject(), token);
                return buffer[..read];
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>What a new handle finds.</summary>
        public Task<byte[]> ReadAllAsync() => Manager.ReadAllBytesAsync(FilePath);

        public async ValueTask DisposeAsync()
        {
            if (_recorded != null)
            {
                await _recorded.DisposeAsync();
                return;
            }

            Manager.Dispose();
            Directory.Delete(_directory!, recursive: true);
        }
    }
}
