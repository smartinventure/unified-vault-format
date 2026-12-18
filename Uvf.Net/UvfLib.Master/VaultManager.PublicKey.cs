using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Public-Key Users

        /// <summary>
        /// Generates a fresh user key pair (P-384). Returns the public key (SubjectPublicKeyInfo) to hand
        /// to an admin for granting access, and the private key as password-encrypted PKCS#8 for the user
        /// to store. The admin never needs the private key.
        /// </summary>
        public static (byte[] PublicKey, byte[] EncryptedPrivateKey) GenerateUserKeyPair(char[] privateKeyPassword)
        {
            ArgumentNullException.ThrowIfNull(privateKeyPassword);
            using var keyPair = EcdhKeyMaterial.GenerateKeyPair();
            return (EcdhKeyMaterial.ExportPublicKey(keyPair), EcdhKeyMaterial.ExportEncryptedPrivateKey(keyPair, privateKeyPassword));
        }

        /// <summary>Opens the UVF vault in a folder with the private key of a user instead of a password.</summary>
        /// <param name="vaultPath">The vault's folder.</param>
        /// <param name="privateKey">The user's private key.</param>
        /// <param name="userId">See <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, ILogger)"/>.</param>
        /// <param name="pins">See <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, ILogger)"/>.</param>
        /// <param name="logger">See <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, ILogger)"/>.</param>
        /// <exception cref="UvfLib.Core.Api.InvalidCredentialException">The key does not open the vault.</exception>
        public static async Task<VaultManager> LoadUvfVaultWithKeyAsync(string vaultPath, ECDiffieHellman privateKey, string? userId = null, SeedPins? pins = null, ILogger? logger = null)
        {
            IStorage storage = await OpenLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            return await LoadUvfVaultWithKeyAsync(storage, privateKey, StorageRoot, userId, pins, ownsStorage: true, logger).ConfigureAwait(false);
        }

        /// <summary>
        /// Like <see cref="LoadUvfVaultWithKeyAsync(string, ECDiffieHellman, string, SeedPins, ILogger)"/>, for a vault in the
        /// folder <paramref name="vaultBasePath"/> of any storage.
        /// </summary>
        public static Task<VaultManager> LoadUvfVaultWithKeyAsync(
            IStorage storage, ECDiffieHellman privateKey, string vaultBasePath, string? userId = null, SeedPins? pins = null, bool ownsStorage = false, ILogger? logger = null)
            => OpenUvfVaultAsync(storage, vaultBasePath, ownsStorage, async store =>
            {
                ArgumentNullException.ThrowIfNull(privateKey);
                return await Common.StoredVaultFile.OpenAsync(
                    store, new EcdhPrivateKey(privateKey), pins ?? SeedPins.None, userId, CancellationToken.None).ConfigureAwait(false);
            }, logger);

        /// <summary>
        /// Like <see cref="LoadUvfVaultWithKeyAsync(string, ECDiffieHellman, string, SeedPins, ILogger)"/>, with a private key as
        /// password-encrypted PKCS#8.
        /// </summary>
        public static async Task<VaultManager> LoadUvfVaultWithEncryptedKeyAsync(
            string vaultPath, byte[] encryptedPrivateKey, char[] keyPassword, string? userId = null, SeedPins? pins = null, ILogger? logger = null)
        {
            using var key = EcdhKeyMaterial.ImportEncryptedPrivateKey(encryptedPrivateKey, keyPassword);
            return await LoadUvfVaultWithKeyAsync(vaultPath, key, userId, pins, logger).ConfigureAwait(false);
        }

        #endregion
    }
}
