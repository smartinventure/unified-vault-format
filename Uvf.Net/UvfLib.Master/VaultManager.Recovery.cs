// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Globalization;
using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Recovery Key

        internal const string BackupTimestampFormat = "yyyyMMddHHmmss";

        /// <summary>
        /// Creates the recovery key of a UVF vault as a list of words (see <see cref="UvfRecoveryKey"/>).
        /// The password is asked for again on purpose, like Cryptomator does, so an unlocked but
        /// unattended vault does not hand out its key.
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="password">The password of any user of the vault</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <param name="pins">The <see cref="SeedDigests"/> stored when the vault was last used</param>
        /// <returns>The recovery key words, separated by single spaces</returns>
        /// <exception cref="InvalidCredentialException">The password is wrong.</exception>
        /// <exception cref="VaultFileRolledBackException">A pinned seed is missing: the file is an older or forged version.</exception>
        public static async Task<string> CreateUvfRecoveryKeyAsync(
            IStorage storage, string vaultBasePath, char[] password, CancellationToken cancellationToken = default, SeedPins? pins = null)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(password);

            (_, UvfPayload opened) = await Common.StoredVaultFile.OpenAsync(
                new Common.VaultFileStore(storage, vaultBasePath), password, pins ?? SeedPins.None, expectedRecipient: null, cancellationToken).ConfigureAwait(false);
            using UvfPayload payload = opened;
            using UvfRecoveryKey recoveryKey = UvfRecoveryKey.FromPayload(payload, payload.SpecVersion);
            return recoveryKey.ToWords();
        }

        /// <summary>
        /// Creates the recovery key of a Cryptomator vault: the 44 words Cryptomator itself shows,
        /// usable in Cryptomator's "Recover vault" as well (see <see cref="CryptomatorRecoveryKey"/>).
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="password">The vault's password</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>The recovery key words, separated by single spaces</returns>
        /// <exception cref="UnauthorizedAccessException">The password is wrong.</exception>
        public static async Task<string> CreateCryptomatorRecoveryKeyAsync(IStorage storage, string vaultBasePath, char[] password, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(password);

            byte[] masterkeyContent = await new Common.VaultFileStore(storage, vaultBasePath)
                .ReadAllBytesAsync(CryptomatorMasterkeyFileName, cancellationToken).ConfigureAwait(false);
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            try
            {
                using var masterkey = UvfLib.Vault.VaultHandler.UnlockCryptomatorV8Masterkey(masterkeyContent, passwordBytes);
                using var recoveryKey = CryptomatorRecoveryKey.FromMasterkey(masterkey);
                return recoveryKey.ToWords();
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(passwordBytes);
            }
        }

        /// <summary>
        /// Creates the recovery key of the vault at <paramref name="vaultBasePath"/>, whichever format
        /// it has: a UVF key for a <c>vault.uvf</c>, Cryptomator's key for a <c>masterkey.cryptomator</c>.
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="password">The vault's password</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <param name="pins">For a UVF vault, the <see cref="SeedDigests"/> stored when it was last used</param>
        /// <exception cref="FileNotFoundException">There is no vault at this location.</exception>
        /// <exception cref="InvalidCredentialException">The password of a UVF vault is wrong.</exception>
        /// <exception cref="UnauthorizedAccessException">The password of a Cryptomator vault is wrong.</exception>
        public static async Task<string> CreateRecoveryKeyAsync(
            IStorage storage, string vaultBasePath, char[] password, CancellationToken cancellationToken = default, SeedPins? pins = null)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            var vaultFiles = new Common.VaultFileStore(storage, vaultBasePath);
            if (await vaultFiles.ExistsAsync(UvfVaultFileName, cancellationToken).ConfigureAwait(false))
            {
                return await CreateUvfRecoveryKeyAsync(storage, vaultBasePath, password, cancellationToken, pins).ConfigureAwait(false);
            }

            if (await vaultFiles.ExistsAsync(CryptomatorMasterkeyFileName, cancellationToken).ConfigureAwait(false))
            {
                return await CreateCryptomatorRecoveryKeyAsync(storage, vaultBasePath, password, cancellationToken).ConfigureAwait(false);
            }

            // A save of vault.uvf may have been interrupted.
            if ((await vaultFiles.ListTemporaryFilesAsync(UvfVaultFileName, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                return await CreateUvfRecoveryKeyAsync(storage, vaultBasePath, password, cancellationToken, pins).ConfigureAwait(false);
            }

            throw new FileNotFoundException("There is no vault at this location.");
        }

        /// <summary>
        /// Creates the recovery key of this open vault. See <see cref="CreateRecoveryKeyAsync(IStorage, string, char[], CancellationToken, SeedPins)"/>.
        /// </summary>
        public Task<string> CreateRecoveryKeyAsync(char[] password, CancellationToken cancellationToken = default)
        {
            EnsureOpen();
            return _vaultFormat == VaultFormat.UvfV3
                ? CreateUvfRecoveryKeyAsync(_baseStorage!, _vaultBasePath!, password, cancellationToken, new SeedPins(SeedDigests))
                : CreateCryptomatorRecoveryKeyAsync(_baseStorage!, _vaultBasePath!, password, cancellationToken);
        }

        /// <summary>
        /// Gives a Cryptomator vault a new password from its recovery key, also when
        /// <c>masterkey.cryptomator</c> is missing or damaged; a key from Cryptomator itself works too.
        /// An existing <c>masterkey.cryptomator</c> is kept as <c>masterkey.cryptomator.&lt;time&gt;.bak</c>.
        /// </summary>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="recoveryKey">The recovery key words</param>
        /// <param name="newPassword">The new password</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <exception cref="FormatException">The recovery key is incomplete or contains a wrong word.</exception>
        /// <exception cref="InvalidOperationException">The recovery key belongs to a different vault.</exception>
        /// <exception cref="FileNotFoundException"><c>vault.cryptomator</c>, which identifies the vault, is missing.</exception>
        public static async Task RecoverCryptomatorVaultAsync(IStorage storage, string vaultBasePath, string recoveryKey, char[] newPassword, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(recoveryKey);
            ArgumentNullException.ThrowIfNull(newPassword);
            if (newPassword.Length == 0)
            {
                throw new ArgumentException("The new password must not be empty.", nameof(newPassword));
            }

            var vaultFiles = new Common.VaultFileStore(storage, vaultBasePath);
            if (!await vaultFiles.ExistsAsync(CryptomatorVaultConfigFileName, cancellationToken).ConfigureAwait(false))
            {
                throw new FileNotFoundException("The vault's configuration file is missing.", CryptomatorVaultConfigFileName);
            }

            byte[] vaultConfig = await vaultFiles.ReadAllBytesAsync(CryptomatorVaultConfigFileName, cancellationToken).ConfigureAwait(false);
            byte[] newPasswordBytes = Encoding.UTF8.GetBytes(newPassword);
            try
            {
                using var key = CryptomatorRecoveryKey.Parse(recoveryKey);
                using var masterkey = key.ToMasterkey();
                if (!UvfLib.Vault.VaultHandler.IsCryptomatorV8VaultConfigSignedBy(vaultConfig, masterkey))
                {
                    throw new InvalidOperationException("The recovery key does not belong to the vault at this location.");
                }

                if (await vaultFiles.ExistsAsync(CryptomatorMasterkeyFileName, cancellationToken).ConfigureAwait(false))
                {
                    byte[] previous = await vaultFiles.ReadAllBytesAsync(CryptomatorMasterkeyFileName, cancellationToken).ConfigureAwait(false);
                    string backupName = $"{CryptomatorMasterkeyFileName}.{DateTime.UtcNow.ToString(BackupTimestampFormat, CultureInfo.InvariantCulture)}.bak";
                    await vaultFiles.WriteAllBytesAsync(backupName, previous, cancellationToken).ConfigureAwait(false);
                }

                byte[] masterkeyContent = UvfLib.Vault.VaultHandler.CreateCryptomatorV8MasterkeyFileContent(masterkey, newPasswordBytes);
                await vaultFiles.WriteAllBytesAsync(CryptomatorMasterkeyFileName, masterkeyContent, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(newPasswordBytes);
            }
        }

        /// <summary>
        /// Gives a UVF vault a new password from its recovery key, also when <c>vault.uvf</c> is missing or damaged. The new
        /// <c>vault.uvf</c> has only the admin user with <paramref name="newPassword"/>; other users have to be added again.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The vault gets a new seed, so <paramref name="recoveryKey"/> is outdated afterwards: show the returned one to the
        /// user and say so. Also store the <see cref="SeedDigests"/> of the vault again when it is opened. If this call
        /// fails after the new file was written, the vault may open with the new password nevertheless; then create the
        /// recovery key with <see cref="CreateUvfRecoveryKeyAsync"/>.
        /// </para>
        /// <para>
        /// An existing <c>vault.uvf</c> is kept as <c>vault.uvf.&lt;UTC time&gt;.&lt;32 hex digits&gt;.bak</c>, written only once
        /// nothing can stop the recovery any more except an error of the storage. Files of interrupted saves
        /// (<c>vault.uvf.&lt;32 hex digits&gt;.tmp</c>) get the additional extension <c>.bak</c>. Otherwise, if vault.uvf got
        /// lost again, opening the vault could put one of them in place, and a removed user would be back. The old passwords
        /// still open these copies, so delete them when the vault works.
        /// </para>
        /// <para>
        /// Nobody should use the vault meanwhile: a file that another program writes with a newer seed during the recovery
        /// may not be noticed. A link of the file system inside the vault's "d" folder stops the recovery with an
        /// <see cref="IOException"/> that names it: what is behind it can't be checked.
        /// </para>
        /// </remarks>
        /// <param name="storage">The storage that holds the vault</param>
        /// <param name="vaultBasePath">The vault's folder inside <paramref name="storage"/></param>
        /// <param name="recoveryKey">The recovery key words</param>
        /// <param name="newPassword">The new admin password</param>
        /// <param name="cancellationToken">Cancellation token. It has no effect any more once something is written</param>
        /// <param name="pins">The <see cref="SeedDigests"/> stored when the vault was last used</param>
        /// <returns>The new recovery key words, separated by single spaces</returns>
        /// <exception cref="FormatException">The recovery key is incomplete, contains a wrong word or has an old format.</exception>
        /// <exception cref="InvalidOperationException">The recovery key belongs to a different vault.</exception>
        /// <exception cref="RecoveryKeyOutdatedException">
        /// A file in the vault or a pin needs a seed that the recovery key lacks. Nothing was written.
        /// </exception>
        /// <exception cref="VaultFileChangedException"><c>vault.uvf</c> was changed during the recovery. Repeat it.</exception>
        /// <exception cref="IOException">The storage failed, or the vault contains a link of the file system.</exception>
        public static async Task<string> RecoverUvfVaultAsync(
            IStorage storage, string vaultBasePath, string recoveryKey, char[] newPassword, CancellationToken cancellationToken = default, SeedPins? pins = null)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(vaultBasePath);
            ArgumentNullException.ThrowIfNull(recoveryKey);
            ArgumentNullException.ThrowIfNull(newPassword);
            if (newPassword.Length == 0)
            {
                throw new ArgumentException("The new password must not be empty.", nameof(newPassword));
            }

            UvfPayload payload;
            using (UvfRecoveryKey key = UvfRecoveryKey.Parse(recoveryKey))
            {
                payload = key.ToPayload();
            }

            using (payload)
            {
                return await new Common.UvfVaultRecovery(storage, vaultBasePath)
                    .RecoverAsync(payload, newPassword, pins ?? SeedPins.None, cancellationToken).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
