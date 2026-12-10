// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Globalization;
using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Recovery Key

        private const string BackupTimestampFormat = "yyyyMMddHHmmss";

        /// <summary>
        /// Creates the recovery key of a UVF vault as a list of words (see <see cref="UvfRecoveryKey"/>).
        /// The password is asked for again on purpose, like Cryptomator does, so an unlocked but
        /// unattended vault does not hand out its key.
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="password">The password of any user of the vault</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The recovery key words, separated by single spaces</returns>
        public static async Task<string> CreateUvfRecoveryKeyAsync(IStorage storage, string vaultBasePath, char[] password, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(password);

            byte[] vaultFileContent = await new Common.VaultFileStore(storage, vaultBasePath)
                .ReadAllBytesAsync(UvfVaultFileName, cancellationToken).ConfigureAwait(false);
            UvfMasterkeyPayload payload = MultiUserJweVaultManager.LoadMultiUserVault(Encoding.UTF8.GetString(vaultFileContent), password, null);
            using UvfRecoveryKey recoveryKey = UvfRecoveryKey.FromPayload(payload);
            return recoveryKey.ToWords();
        }

        /// <summary>
        /// Creates the recovery key of this open UVF vault. See <see cref="CreateUvfRecoveryKeyAsync"/>.
        /// </summary>
        /// <exception cref="NotSupportedException">The vault is a Cryptomator vault.</exception>
        public Task<string> CreateRecoveryKeyAsync(char[] password, CancellationToken cancellationToken = default)
        {
            EnsureOpen();
            if (_vaultFormat != VaultFormat.UvfV3)
            {
                throw new NotSupportedException("Recovery keys are available for UVF vaults.");
            }

            return CreateUvfRecoveryKeyAsync(_baseStorage!, _vaultBasePath!, password, cancellationToken);
        }

        /// <summary>
        /// Gives a UVF vault a new password from its recovery key, also when <c>vault.uvf</c> is
        /// missing or damaged. An existing <c>vault.uvf</c> is kept as <c>vault.uvf.&lt;time&gt;.bak</c>.
        /// The new <c>vault.uvf</c> has only the admin user with <paramref name="newPassword"/>; other
        /// users have to be added again.
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="recoveryKey">The recovery key words</param>
        /// <param name="newPassword">The new admin password</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <exception cref="FormatException">The recovery key is incomplete or contains a wrong word.</exception>
        /// <exception cref="InvalidOperationException">The recovery key belongs to a different vault.</exception>
        public static async Task RecoverUvfVaultAsync(IStorage storage, string vaultBasePath, string recoveryKey, char[] newPassword, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(recoveryKey);
            ArgumentNullException.ThrowIfNull(newPassword);
            if (newPassword.Length == 0)
            {
                throw new ArgumentException("The new password must not be empty.", nameof(newPassword));
            }

            UvfMasterkeyPayload payload;
            using (UvfRecoveryKey key = UvfRecoveryKey.Parse(recoveryKey))
            {
                payload = key.ToPayload();
            }

            payload.Config!.CreatedByVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString();
            await EnsureRecoveryKeyMatchesVaultAsync(storage, vaultBasePath, payload, cancellationToken).ConfigureAwait(false);

            var vaultFiles = new Common.VaultFileStore(storage, vaultBasePath);
            if (await vaultFiles.ExistsAsync(UvfVaultFileName, cancellationToken).ConfigureAwait(false))
            {
                byte[] previous = await vaultFiles.ReadAllBytesAsync(UvfVaultFileName, cancellationToken).ConfigureAwait(false);
                string backupName = $"{UvfVaultFileName}.{DateTime.UtcNow.ToString(BackupTimestampFormat, CultureInfo.InvariantCulture)}.bak";
                await vaultFiles.WriteAllBytesAsync(backupName, previous, cancellationToken).ConfigureAwait(false);
            }

            string jwe = MultiUserJweVaultManager.CreateMultiUserVault(payload, new Dictionary<string, char[]>(), newPassword, KeyDerivationParameters.Default().ToInternal());
            await vaultFiles.WriteAllBytesAsync(UvfVaultFileName, Encoding.UTF8.GetBytes(jwe), cancellationToken).ConfigureAwait(false);
        }

        private static async Task EnsureRecoveryKeyMatchesVaultAsync(IStorage storage, string vaultBasePath, UvfMasterkeyPayload payload, CancellationToken cancellationToken)
        {
            char[] ephemeral = Guid.NewGuid().ToString("N").ToCharArray();
            byte[] ephemeralBytes = Encoding.UTF8.GetBytes(ephemeral);
            string rootDirectoryPath;
            try
            {
                string singleUserJwe = MultiUserJweVaultManager.CreateSingleUserVault(payload, ephemeralBytes);
                using UvfLib.Vault.VaultHandler vault = UvfLib.Vault.VaultHandler.LoadUvfVault(Encoding.UTF8.GetBytes(singleUserJwe), ephemeralBytes);
                rootDirectoryPath = Common.PathNormalizer.CombineWithMountPoint(
                    vaultBasePath,
                    Common.PathNormalizer.NormalizeVaultDirectoryPath(vault.GetRootDirectoryPath()));
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(ephemeralBytes);
                Array.Clear(ephemeral, 0, ephemeral.Length);
            }

            if (!await storage.DirectoryExistsAsync(rootDirectoryPath, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The recovery key does not belong to the vault at this location.");
            }
        }

        #endregion
    }
}
