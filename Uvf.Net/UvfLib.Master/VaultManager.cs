// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using StorageLib.Abstractions;
using StorageLib.Streaming;
using UvfLib.Master.Decorators;
using UvfLib.Vault;
using System.Text;

namespace UvfLib.Master
{
    /// <summary>
    /// High-level vault manager that provides an easy-to-use API for vault operations.
    /// Supports different storage connectors and vault formats (Cryptomator V8, UVF V3).
    /// Uses forward-slash path normalization for cross-platform compatibility.
    /// Implements secure memory management for passwords and cryptographic keys.
    /// </summary>
    public partial class VaultManager : IDisposable, IStreamStorage
    {
        private IStorage? _baseStorage;
        private VaultHandler? _vault;
        private IStreamStorage? _vaultStorage; // GENERALIZED: From CryptomatorStorageDecorator to support multiple vault formats
        private string? _vaultBasePath;
        private VaultFormat _vaultFormat; // NEW: To track the current vault format
        private bool _isOpen;
        private bool _ownsStorage; // Track if we created the storage
        private bool _disposed;

        /// <summary>
        /// Defines the vault format being used.
        /// </summary>
        public enum VaultFormat
        {
            CryptomatorV8,
            UvfV3
        }

        #region Factory Methods - Cryptomator

        /// <summary>
        /// Creates a new Cryptomator V8 vault at the specified path using LocalStorage
        /// </summary>
        /// <exception cref="UvfLib.Core.Api.VaultExistsException">The folder already has a vault, which is not changed.</exception>
        public static async Task<VaultManager> CreateCryptomatorVaultAsync(string vaultPath, char[] password)
        {
            var storage = await CreateLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            return await CreateCryptomatorVaultAsync(storage, password, StorageRoot, ownsStorage: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Loads an existing Cryptomator V8 vault from the specified path using LocalStorage
        /// </summary>
        public static async Task<VaultManager> LoadCryptomatorVaultAsync(string vaultPath, char[] password)
        {
            var storage = await OpenLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            return await LoadCryptomatorVaultAsync(storage, password, StorageRoot, ownsStorage: true).ConfigureAwait(false);
        }

        /// <summary>
        /// Creates a new Cryptomator V8 vault using the provided storage connector.
        /// <paramref name="vaultBasePath"/> is the vault's folder inside <paramref name="storage"/>
        /// (<c>"/"</c> for the storage root), not a path on this computer.
        /// </summary>
        /// <exception cref="UvfLib.Core.Api.VaultExistsException">The folder already has a vault, which is not changed.</exception>
        public static async Task<VaultManager> CreateCryptomatorVaultAsync(IStorage storage, char[] password, string vaultBasePath, bool ownsStorage = false)
        {
            var manager = new VaultManager();
            await manager.InitializeNewCryptomatorVaultAsync(storage, password, vaultBasePath, ownsStorage);
            return manager;
        }

        /// <summary>
        /// Loads an existing Cryptomator V8 vault using the provided storage connector.
        /// <paramref name="vaultBasePath"/> is the vault's folder inside <paramref name="storage"/>.
        /// </summary>
        public static async Task<VaultManager> LoadCryptomatorVaultAsync(IStorage storage, char[] password, string vaultBasePath, bool ownsStorage = false)
        {
            var manager = new VaultManager();
            await manager.InitializeExistingCryptomatorVaultAsync(storage, password, vaultBasePath, ownsStorage);
            return manager;
        }

        #endregion

        #region Vault Management

        /// <summary>
        /// Closes the vault and optionally disposes the underlying storage
        /// </summary>
        public async Task CloseVaultAsync()
        {
            if (_isOpen && !_disposed)
            {
                try
                {
                    // Writes what files that are still open hold, which can fail.
                    (_vaultStorage as IDisposable)?.Dispose();
                }
                finally
                {
                    _vaultStorage = null;
                    await CloseStorageAndKeysAsync();
                }
            }
        }

        private async Task CloseStorageAndKeysAsync()
        {
            try
            {
                if (_ownsStorage && _baseStorage != null)
                {
                    if (_baseStorage is IAsyncDisposable asyncDisposableBase)
                        await asyncDisposableBase.DisposeAsync();
                    else if (_baseStorage is IDisposable disposableBase)
                        disposableBase.Dispose();

                    _baseStorage = null;
                }
            }
            finally
            {
                // Securely dispose vault (clears cryptographic keys)
                _vault?.Dispose();
                _vault = null;
                _isOpen = false;
            }
        }

        #endregion


        #region Private Implementation - Cryptomator

        private async Task InitializeNewCryptomatorVaultAsync(IStorage storage, char[] password, string vaultBasePath, bool ownsStorage)
        {
            _baseStorage = storage ?? throw new ArgumentNullException(nameof(storage));
            _vaultBasePath = vaultBasePath ?? throw new ArgumentNullException(nameof(vaultBasePath));
            _ownsStorage = ownsStorage;
            _vaultFormat = VaultFormat.CryptomatorV8;

            Common.VaultFileStore? vaultFiles = null;
            var written = new List<(string Name, byte[] Content)>();
            IDisposable? entered = null;
            try
            {
                vaultFiles = new Common.VaultFileStore(_baseStorage, _vaultBasePath);
                entered = await vaultFiles.LockAsync(CancellationToken.None).ConfigureAwait(false);
                await vaultFiles.EnsureNoVaultAsync().ConfigureAwait(false);

                // TODO: Update VaultHandler to use char[] passwords
                byte[] passwordBytes = System.Text.Encoding.UTF8.GetBytes(password);
                try
                {
                    var (masterkeyContent, vaultConfigContent) = VaultHandler.CreateNewCryptomatorV8VaultFiles(passwordBytes);
                    // Added before the write, which can create the file and still fail (a lost answer of a server). The
                    // cleanup recognizes our files by their content, which holds random keys.
                    written.Add((CryptomatorMasterkeyFileName, masterkeyContent));
                    await vaultFiles.WriteNewAsync(CryptomatorMasterkeyFileName, masterkeyContent).ConfigureAwait(false);
                    written.Add((CryptomatorVaultConfigFileName, vaultConfigContent));
                    await vaultFiles.WriteNewAsync(CryptomatorVaultConfigFileName, vaultConfigContent).ConfigureAwait(false);
                }
                finally
                {
                    // Clear the temporary password bytes from memory
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(passwordBytes);
                }

                // Load the newly created vault
                await LoadCryptomatorVaultInternalAsync(password);

                // CreateNewCryptomatorV8VaultComplete writes the masterkey + vault config but does not
                // materialize the root CONTENT directory (d/XX/...). Create it through the storage now so
                // the vault is immediately mountable (ReadDir("/") would otherwise fail on a fresh vault).
                await EnsureRootContentDirectoryAsync().ConfigureAwait(false);

                _isOpen = true;
            }
            catch
            {
                // Nobody got this vault, so nothing is encrypted with its keys. Its files would only stop a second attempt.
                // Files of somebody else who created a vault here at the same time stay.
                foreach ((string name, byte[] content) in written)
                {
                    await vaultFiles!.TryDeleteAsync(name, content).ConfigureAwait(false);
                }

                // Cleanup on failure
                if (_ownsStorage && storage is IDisposable disposable)
                {
                    disposable.Dispose();
                }
                throw;
            }
            finally
            {
                entered?.Dispose();
            }
        }
        
        private async Task InitializeExistingCryptomatorVaultAsync(IStorage storage, char[] password, string vaultBasePath, bool ownsStorage)
        {
            _baseStorage = storage;
            _vaultBasePath = vaultBasePath;
            _ownsStorage = ownsStorage;
            _vaultFormat = VaultFormat.CryptomatorV8;

            try
            {
                // Load existing vault
                await LoadCryptomatorVaultInternalAsync(password);

                // Self-heal: ensure the root content directory exists (older/partial vaults may lack it).
                await EnsureRootContentDirectoryAsync().ConfigureAwait(false);

                _isOpen = true;
            }
            catch
            {
                // Cleanup on failure
                if (_ownsStorage && storage is IDisposable disposable)
                {
                    disposable.Dispose();
                }
                throw;
            }
        }

        private async Task LoadCryptomatorVaultInternalAsync(char[] password)
        {
            byte[] masterkeyBytes = await new Common.VaultFileStore(_baseStorage!, _vaultBasePath!)
                .ReadAllBytesAsync(CryptomatorMasterkeyFileName).ConfigureAwait(false);

            // TODO: Update VaultHandler to use char[] passwords
            byte[] passwordBytes = System.Text.Encoding.UTF8.GetBytes(password);
            try
            {
                _vault = VaultHandler.LoadCryptomatorV8Vault(masterkeyBytes, passwordBytes);
            }
            finally
            {
                // Clear the temporary password bytes from memory
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(passwordBytes);
            }

            // Create vault storage decorator
            _vaultStorage = new CryptomatorStorageDecorator(
                _baseStorage!,
                _vault,
                _vaultBasePath!,
                logger: null
            );
        }

        /// <summary>
        /// Ensures the vault's ROOT content directory exists on the backend. A freshly created vault has
        /// its masterkey/config written but not the root content directory (d/XX/...); without it the
        /// first ReadDir("/") fails and the vault is not mountable. Idempotent — a no-op once the
        /// directory exists (e.g. on subsequent loads).
        /// </summary>
        private async Task EnsureRootContentDirectoryAsync()
        {
            if (_vault == null || _baseStorage == null || string.IsNullOrEmpty(_vaultBasePath))
            {
                return;
            }

            string rootDirPath = Common.PathNormalizer.NormalizeVaultDirectoryPath(_vault.GetRootDirectoryPath());
            string rootContentDir = Common.PathNormalizer.CombineWithMountPoint(_vaultBasePath, rootDirPath);
            if (!await _baseStorage.DirectoryExistsAsync(rootContentDir).ConfigureAwait(false))
            {
                await Common.StorageDirectory.CreateWithParentsAsync(_baseStorage, rootContentDir).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private Implementation - Common

        /// <summary>The vault path that means "the root of the storage".</summary>
        public const string StorageRoot = "/";

        /// <summary>The key file of a UVF vault.</summary>
        public const string UvfVaultFileName = "vault.uvf";

        /// <summary>The key file of a Cryptomator V8 vault.</summary>
        public const string CryptomatorMasterkeyFileName = "masterkey.cryptomator";

        /// <summary>The signed configuration file of a Cryptomator V8 vault.</summary>
        public const string CryptomatorVaultConfigFileName = "vault.cryptomator";

        private static async Task<IStorage> CreateLocalVaultFolderStorageAsync(string vaultPath)
        {
            ArgumentException.ThrowIfNullOrEmpty(vaultPath);
            string fullPath = Path.GetFullPath(vaultPath);
            Directory.CreateDirectory(fullPath);
            return await StorageFactory.CreateInitializedLocalStorageAsync(fullPath).ConfigureAwait(false);
        }

        private static async Task<IStorage> OpenLocalVaultFolderStorageAsync(string vaultPath)
        {
            ArgumentException.ThrowIfNullOrEmpty(vaultPath);
            return await StorageFactory.CreateInitializedLocalStorageAsync(Path.GetFullPath(vaultPath)).ConfigureAwait(false);
        }

        private void EnsureOpen()
        {
            if (!_isOpen || _disposed)
                throw new InvalidOperationException("Vault is not open");
        }

        private string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "/";

            // The UVF storage has its own rules: a backslash can be part of a name there.
            if (_vaultFormat == VaultFormat.UvfV3) return path;

            // A backslash is no separator in a Cryptomator vault either (CryptomatorPath), so it is left as it is.
            // Remove duplicate slashes (including leading ones)
            while (path.Contains("//"))
                path = path.Replace("//", "/");

            // Ensure path starts with exactly one forward slash
            path = path.TrimStart('/');
            if (!string.IsNullOrEmpty(path))
                path = "/" + path;
            else
                path = "/";

            return path;
        }

        #endregion

        #region Disposal

        public void Dispose()
        {
            if (!_disposed)
            {
                CloseVaultAsync().Wait();
                _disposed = true;
                GC.SuppressFinalize(this);
            }
        }

        #endregion
    }
} 