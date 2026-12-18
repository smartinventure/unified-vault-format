using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Master;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// A fresh vault in a temp folder whose decorator sits on a <see cref="RecordingStorageProxy"/> over a real
    /// LocalStorage. Disposing it closes the vault and removes the folder.
    /// </summary>
    internal sealed class RecordedVault : IAsyncDisposable
    {
        public const string Password = "recorded-vault-pass-123";
        private readonly string _directory;

        private readonly bool _ownsDirectory;

        private RecordedVault(string directory, VaultManager manager, RecordingStorageProxy recorder, bool ownsDirectory = true)
        {
            _directory = directory;
            _ownsDirectory = ownsDirectory;
            Manager = manager;
            Recorder = recorder;
        }

        public VaultManager Manager { get; }

        public RecordingStorageProxy Recorder { get; }

        /// <summary>The folder with the vault.</summary>
        public string DirectoryPath => _directory;

        /// <summary>The encrypted files below the vault.</summary>
        public string[] PhysicalFiles() => Directory.GetFiles(_directory, "*", SearchOption.AllDirectories);

        /// <summary>The folders below the vault, also empty ones.</summary>
        public string[] PhysicalFolders() => Directory.GetDirectories(_directory, "*", SearchOption.AllDirectories);

        /// <param name="format">The format of the vault.</param>
        /// <param name="options">Options for a UVF vault.</param>
        /// <param name="wrap">Puts something between the recorder and the LocalStorage, which can act like another storage.</param>
        /// <param name="logger">Gets the log of a UVF vault.</param>
        /// <param name="basePath">The folder of the vault in the storage.</param>
        /// <param name="prepare">Gets the recorder before the vault is created.</param>
        public static async Task<RecordedVault> CreateAsync(
            TestVaultFormat format, UvfVaultOptions? options = null, Func<IStorage, IStorage>? wrap = null, ILogger? logger = null,
            string basePath = VaultManager.StorageRoot, Action<RecordingStorageProxy>? prepare = null)
        {
            string directory = Path.Combine(Path.GetTempPath(), $"uvf-recorded-{format}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            IStorage localStorage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(directory);
            IStorage recordedStorage = RecordingStorageProxy.Wrap(wrap?.Invoke(localStorage) ?? localStorage, out var recorder);
            prepare?.Invoke(recorder);
            char[] password = Password.ToCharArray();

            VaultManager manager = format == TestVaultFormat.Cryptomator
                ? await VaultManager.CreateCryptomatorVaultAsync(recordedStorage, password, basePath, ownsStorage: true)
                : await VaultManager.CreateUvfVaultAsync(recordedStorage, password, basePath, options, ownsStorage: true, logger);

            return new RecordedVault(directory, manager, recorder);
        }

        /// <summary>Opens the same UVF vault once more, as another client does. The folder still belongs to this vault.</summary>
        public async Task<RecordedVault> OpenAgainAsync()
        {
            IStorage localStorage = await UvfLib.Master.StorageFactory.CreateInitializedLocalStorageAsync(_directory);
            IStorage recordedStorage = RecordingStorageProxy.Wrap(localStorage, out var recorder);
            VaultManager manager = await VaultManager.LoadUvfVaultAsync(
                recordedStorage, Password.ToCharArray(), VaultManager.StorageRoot, ownsStorage: true);
            return new RecordedVault(_directory, manager, recorder, ownsDirectory: false);
        }

        public ValueTask DisposeAsync()
        {
            Manager.Dispose();
            if (!_ownsDirectory)
            {
                return ValueTask.CompletedTask;
            }

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A handle the OS has not released yet only leaves a temp folder behind.
            }

            return ValueTask.CompletedTask;
        }
    }
}
