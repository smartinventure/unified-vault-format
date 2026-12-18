using UvfLib.Core.Jwe;
using UvfLib.Master.Common;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        // One change of the vault file at a time.
        private readonly SemaphoreSlim _vaultFileLock = new(1, 1);

        // Null for a Cryptomator vault.
        private StoredVaultFile? _storedVaultFile;

        #region Users and Passwords of an Open UVF Vault

        // All of these replace vault.uvf, or fail and leave the vault as it was. If the stored file is not the one that
        // was opened or last saved, they throw VaultFileChangedException, and the vault has to be opened again.

        /// <summary>
        /// The digests of all seeds in the vault, current after every change. They are not secret. Store them outside the
        /// vault after opening it and after every change, and pass them when opening it the next time: only then an old
        /// vault file is noticed, with which a removed user could get in again.
        /// </summary>
        /// <exception cref="InvalidOperationException">This is not an open UVF vault.</exception>
        public IReadOnlyList<byte[]> SeedDigests => OpenVaultFile.SeedDigests;

        /// <summary>
        /// Everybody who can open the vault besides the administrator. Every user can write to the vault file, so let the
        /// administrator look at this list before a change, and compare <see cref="VaultRecipient.Fingerprint"/> with the
        /// one the user tells: somebody may have replaced a public key.
        /// </summary>
        /// <exception cref="InvalidOperationException">This is not an open UVF vault.</exception>
        public IReadOnlyList<VaultRecipient> Users => OpenVaultFile.Users;

        /// <summary>
        /// Lets a user open the vault with a password. See <see cref="UvfVaultFile.AddPasswordUser"/>. The user ID is stored
        /// unencrypted in <c>vault.uvf</c>: use a random, opaque one (for example a UUID), not a name or e-mail address.
        /// </summary>
        /// <exception cref="UvfLib.Core.Api.InvalidCredentialException">The admin password is wrong.</exception>
        /// <exception cref="UvfLib.Core.Api.VaultFileChangedException">The stored file is not the one that was opened.</exception>
        public Task AddUserAsync(char[] adminPassword, string userId, char[] userPassword, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, file => file.AddPasswordUser(userId, userPassword)), cancellationToken);

        /// <summary>
        /// Lets a user open the vault with a private key (P-384). See <see cref="UvfVaultFile.AddPublicKeyUser"/> and, for
        /// the exceptions, <see cref="AddUserAsync"/>. The user ID is stored unencrypted, as there.
        /// </summary>
        public Task AddPublicKeyUserAsync(char[] adminPassword, string userId, byte[] publicKeySpki, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, file => file.AddPublicKeyUser(userId, publicKeySpki)), cancellationToken);

        /// <summary>
        /// Removes a user and adds a seed, which this vault uses for new files from then on. See
        /// <see cref="UvfVaultFile.RemoveUser"/> and, for the exceptions, <see cref="AddUserAsync"/>.
        /// </summary>
        public Task RemoveUserAsync(char[] adminPassword, string userId, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, file => file.RemoveUser(userId)), cancellationToken);

        /// <summary>
        /// Removes one recipient by its <see cref="VaultRecipient.KeyId"/>, also one that another application added. Adds a
        /// seed like <see cref="RemoveUserAsync"/>.
        /// </summary>
        public Task RemoveRecipientAsync(char[] adminPassword, string keyId, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, file => file.RemoveRecipient(keyId)), cancellationToken);

        /// <summary>
        /// Gives a user a new password and adds a seed. See <see cref="UvfVaultFile.ChangeUserPassword"/> and, for the
        /// exceptions, <see cref="AddUserAsync"/>.
        /// </summary>
        public Task ChangeUserPasswordAsync(char[] adminPassword, string userId, char[] newUserPassword, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, file => file.ChangeUserPassword(userId, newUserPassword)), cancellationToken);

        /// <summary>
        /// Changes the admin password and adds a seed; all users keep their access. If somebody else may know the old
        /// password, use <see cref="ReplaceCompromisedAdminPasswordAsync"/>. See <see cref="UvfVaultFile.ChangeAdminPassword"/>
        /// and, for the exceptions, <see cref="AddUserAsync"/>.
        /// </summary>
        public Task ChangeAdminPasswordAsync(char[] currentPassword, char[] newPassword, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(ChangeAdminPassword(currentPassword, newPassword), cancellationToken);

        /// <summary>
        /// Changes an admin password that somebody else may know, adds a seed and removes all password users. Users with
        /// key pairs stay. See <see cref="UvfVaultFile.ReplaceCompromisedAdminPassword"/> and, for the exceptions,
        /// <see cref="AddUserAsync"/>.
        /// </summary>
        public Task ReplaceCompromisedAdminPasswordAsync(char[] currentPassword, char[] newPassword, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(ReplaceCompromisedAdminPassword(currentPassword, newPassword), cancellationToken);

        /// <summary>
        /// Adds a seed, which this vault uses for new files from then on. See <see cref="UvfVaultFile.RotateSeed"/> and, for
        /// the exceptions, <see cref="AddUserAsync"/>.
        /// </summary>
        public Task RotateSeedAsync(char[] adminPassword, CancellationToken cancellationToken = default)
            => EditVaultFileAsync(new VaultFileEdit(adminPassword, static file => file.RotateSeed()), cancellationToken);

        #endregion

        private StoredVaultFile OpenVaultFile
        {
            get
            {
                EnsureOpen();
                return _storedVaultFile ?? throw new InvalidOperationException("This is not a UVF vault.");
            }
        }

        private static VaultFileEdit ChangeAdminPassword(char[] current, char[] next)
            => new(current, file => file.ChangeAdminPassword(current, next), next);

        private static VaultFileEdit ReplaceCompromisedAdminPassword(char[] current, char[] next)
            => new(current, file => file.ReplaceCompromisedAdminPassword(current, next), next);

        private async Task EditVaultFileAsync(VaultFileEdit edit, CancellationToken cancellationToken)
        {
            await _vaultFileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                StoredVaultFile known = OpenVaultFile;
                var store = new VaultFileStore(_baseStorage!, _vaultBasePath!);
                (StoredVaultFile stored, UvfPayload payload) = await known.EditAsync(store, edit, cancellationToken).ConfigureAwait(false);
                using (payload)
                {
                    // Only now: if anything above failed, the vault goes on with the file it knew.
                    _storedVaultFile = stored;
                    _vault?.AdoptUvfSeeds(payload);
                }
            }
            finally
            {
                _vaultFileLock.Release();
            }
        }
    }
}
