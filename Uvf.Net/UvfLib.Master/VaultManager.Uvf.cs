using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Master.Decorators;
using UvfLib.Vault;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Creating and Opening UVF Vaults

        /// <summary>Creates a UVF vault in a folder, which is created if necessary. The vault has no users yet, only the administrator.</summary>
        /// <param name="vaultPath">The vault's folder.</param>
        /// <param name="adminPassword">The admin password.</param>
        /// <param name="options">Spec version, name shortening and key derivation; null for the defaults.</param>
        /// <param name="logger">Gets what the storage layer reports, with encrypted names only.</param>
        /// <exception cref="UvfLib.Core.Api.VaultExistsException">The folder already has a vault, which is not changed.</exception>
        /// <exception cref="IOException">The folder has files of an interrupted save, or the storage failed.</exception>
        /// <exception cref="ArgumentException">An option is out of bounds, see <see cref="UvfVaultFile.Create(UvfVaultOptions, char[])"/>.</exception>
        public static async Task<VaultManager> CreateUvfVaultAsync(string vaultPath, char[] adminPassword, UvfVaultOptions? options = null, ILogger? logger = null)
        {
            // Checked again with the storage, but this call already creates the folder.
            UvfName.EnsureNormalizationAvailable();
            IStorage storage = await CreateLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            return await CreateUvfVaultAsync(storage, adminPassword, StorageRoot, options, ownsStorage: true, logger).ConfigureAwait(false);
        }

        /// <summary>Like <see cref="CreateUvfVaultAsync(string, char[], UvfVaultOptions, ILogger)"/>, for any storage.</summary>
        /// <param name="storage">The storage.</param>
        /// <param name="adminPassword">The admin password.</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/> ("/" for its root), not a path on this computer.</param>
        /// <param name="options">Spec version, name shortening and key derivation; null for the defaults.</param>
        /// <param name="ownsStorage">Whether the manager disposes the storage, also if this call fails.</param>
        /// <param name="logger">Gets what the storage layer reports, with encrypted names only.</param>
        public static Task<VaultManager> CreateUvfVaultAsync(
            IStorage storage, char[] adminPassword, string vaultBasePath, UvfVaultOptions? options = null, bool ownsStorage = false, ILogger? logger = null)
            => OpenUvfVaultAsync(storage, vaultBasePath, ownsStorage, store =>
            {
                UvfName.EnsureNormalizationAvailable();
                return StoredVaultFile.CreateAsync(store, options ?? UvfVaultOptions.Default, adminPassword, CancellationToken.None);
            }, logger, isNew: true);

        /// <summary>Opens the UVF vault in a folder.</summary>
        /// <param name="vaultPath">The vault's folder.</param>
        /// <param name="password">The password of the administrator or of any user.</param>
        /// <param name="userId">
        /// The user the password probably belongs to ("admin" for the administrator). That user is tried first; with many
        /// users this saves a lot of time. Null tries the administrator first.
        /// </param>
        /// <param name="pins">
        /// The <see cref="SeedDigests"/> stored when the vault was last used. Without them, an older version of the vault
        /// file that somebody put back is not detected.
        /// </param>
        /// <param name="logger">Gets what the storage layer reports, with encrypted names only.</param>
        /// <exception cref="UvfLib.Core.Api.InvalidCredentialException">The password is wrong.</exception>
        /// <exception cref="VaultFileRolledBackException">A pinned seed is missing: the file is an older or forged version.</exception>
        /// <exception cref="InvalidVaultFileException">The file is damaged or does not conform to the specification.</exception>
        /// <exception cref="UvfLib.Core.Api.VaultFileMissingException">
        /// A save was interrupted, and the administrator has to choose the current vault file.
        /// </exception>
        /// <exception cref="FileNotFoundException">There is no UVF vault.</exception>
        public static async Task<VaultManager> LoadUvfVaultAsync(string vaultPath, char[] password, string? userId = null, SeedPins? pins = null, ILogger? logger = null)
        {
            IStorage storage = await OpenLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            return await LoadUvfVaultAsync(storage, password, StorageRoot, userId, pins, ownsStorage: true, logger).ConfigureAwait(false);
        }

        /// <summary>Like <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, ILogger)"/>, for any storage.</summary>
        /// <param name="storage">The storage.</param>
        /// <param name="password">The password of the administrator or of any user.</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/> ("/" for its root), not a path on this computer.</param>
        /// <param name="userId">The user the password probably belongs to.</param>
        /// <param name="pins">The <see cref="SeedDigests"/> stored when the vault was last used.</param>
        /// <param name="ownsStorage">Whether the manager disposes the storage, also if this call fails.</param>
        /// <param name="logger">Gets what the storage layer reports, with encrypted names only.</param>
        public static Task<VaultManager> LoadUvfVaultAsync(
            IStorage storage, char[] password, string vaultBasePath, string? userId = null, SeedPins? pins = null, bool ownsStorage = false, ILogger? logger = null)
            => OpenUvfVaultAsync(storage, vaultBasePath, ownsStorage, store =>
                StoredVaultFile.OpenAsync(store, password, pins ?? SeedPins.None, userId, CancellationToken.None), logger);

        private static async Task<VaultManager> OpenUvfVaultAsync(
            IStorage storage,
            string vaultBasePath,
            bool ownsStorage,
            Func<VaultFileStore, Task<(StoredVaultFile Stored, UvfPayload Payload)>> obtainFile,
            ILogger? logger,
            bool isNew = false)
        {
            ArgumentNullException.ThrowIfNull(storage);
            vaultBasePath = StoragePaths.BaseOf(vaultBasePath);
            var manager = new VaultManager
            {
                _baseStorage = storage,
                _vaultBasePath = vaultBasePath,
                _ownsStorage = ownsStorage,
                _vaultFormat = VaultFormat.UvfV3,
            };
            try
            {
                (StoredVaultFile stored, UvfPayload payload) = await obtainFile(new VaultFileStore(storage, vaultBasePath)).ConfigureAwait(false);
                manager._storedVaultFile = stored;
                using (payload)
                {
                    manager._vault = VaultHandler.LoadUvfVault(payload, payload.SpecVersion);
                }

                manager._vaultStorage = new UvfStorageDecorator(storage, manager._vault, vaultBasePath, logger);
                try
                {
                    await manager.EnsureUvfRootAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (isNew)
                {
                    throw new IOException(
                        "The vault was created, but not its root directory. Don't create it again: loading it creates the directory.", ex);
                }

                manager._isOpen = true;
                return manager;
            }
            catch
            {
                await manager.CloseStorageAndKeysAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Creates the root's content directory if it is missing, as in a new vault, and its dir.uvf. A vault in which only
        /// that file is missing can still be used if the file cannot be written, e.g. on a read-only storage.
        /// </summary>
        private async Task EnsureUvfRootAsync()
        {
            try
            {
                await _vaultStorage!.CreateDirectoryAsync(StorageRoot).ConfigureAwait(false);
            }
            catch (IOException)
            {
                if (!await _vaultStorage!.DirectoryExistsAsync(StorageRoot).ConfigureAwait(false))
                {
                    throw;
                }
            }
        }

        #endregion
    }
}
