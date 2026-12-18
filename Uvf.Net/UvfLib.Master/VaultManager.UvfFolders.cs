using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Master.Common;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        #region Users and Passwords of a UVF Vault in a Folder

        // The same changes as for an open vault, for one that is not open. They return the digests to pin from then on,
        // see SeedDigests. A vault that is open at the same time has to be opened again before it can be changed.

        /// <summary>Like <see cref="AddUserAsync"/>.</summary>
        /// <param name="vaultPath">The vault's folder.</param>
        /// <param name="adminPassword">The admin password.</param>
        /// <param name="userId">
        /// The new user. It is stored unencrypted in <c>vault.uvf</c>: use a random, opaque ID, not a name or e-mail address.
        /// </param>
        /// <param name="userPassword">The new user's password.</param>
        /// <param name="pins">See <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, Microsoft.Extensions.Logging.ILogger)"/>.</param>
        /// <returns>The digests to pin from now on.</returns>
        /// <exception cref="FileNotFoundException">There is no UVF vault.</exception>
        public static Task<IReadOnlyList<byte[]>> AddUserToVaultAsync(
            string vaultPath, char[] adminPassword, string userId, char[] userPassword, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, file => file.AddPasswordUser(userId, userPassword)), pins);

        /// <summary>Like <see cref="AddPublicKeyUserAsync(char[], string, byte[], CancellationToken)"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> AddPublicKeyUserAsync(
            string vaultPath, char[] adminPassword, string userId, byte[] publicKeySpki, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, file => file.AddPublicKeyUser(userId, publicKeySpki)), pins);

        /// <summary>Like <see cref="RemoveUserAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> RemoveUserFromVaultAsync(
            string vaultPath, char[] adminPassword, string userId, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, file => file.RemoveUser(userId)), pins);

        /// <summary>Like <see cref="RemoveRecipientAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> RemoveRecipientFromVaultAsync(
            string vaultPath, char[] adminPassword, string keyId, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, file => file.RemoveRecipient(keyId)), pins);

        /// <summary>
        /// Like <see cref="RemoveUserFromVaultAsync"/>, also for a <see cref="VaultRecipient.Name"/> that a list of users
        /// shows. Such a name removes only the recipient that is listed under it. A name with <c>kid:</c> is looked up by
        /// <see cref="VaultRecipient.KeyIdName"/>, so it also works if the list is older and the recipient is now listed by user ID.
        /// </summary>
        /// <exception cref="KeyNotFoundException">There is no such user or recipient.</exception>
        internal static Task<IReadOnlyList<byte[]>> RemoveListedUserFromVaultAsync(
            string vaultPath, char[] adminPassword, string name, SeedPins? pins = null)
            => EditFolderAsync(
                vaultPath,
                new VaultFileEdit(adminPassword, file =>
                {
                    if (name.StartsWith(VaultRecipient.KeyIdNamePrefix, StringComparison.Ordinal))
                    {
                        VaultRecipient listed = file.Users.FirstOrDefault(user => user.KeyIdName == name)
                            ?? throw new KeyNotFoundException($"The vault file has no recipient '{name}'.");
                        file.RemoveRecipient(listed.KeyId);
                    }
                    else
                    {
                        file.RemoveUser(name);
                    }
                }),
                pins);

        /// <summary>Like <see cref="ChangeUserPasswordAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> ChangeUvfUserPasswordAsync(
            string vaultPath, char[] adminPassword, string userId, char[] newUserPassword, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, file => file.ChangeUserPassword(userId, newUserPassword)), pins);

        /// <summary>Like <see cref="ChangeAdminPasswordAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> ChangeUvfAdminPasswordAsync(
            string vaultPath, char[] currentPassword, char[] newPassword, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, ChangeAdminPassword(currentPassword, newPassword), pins);

        /// <summary>Like <see cref="ReplaceCompromisedAdminPasswordAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> ReplaceCompromisedUvfAdminPasswordAsync(
            string vaultPath, char[] currentPassword, char[] newPassword, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, ReplaceCompromisedAdminPassword(currentPassword, newPassword), pins);

        /// <summary>Like <see cref="RotateSeedAsync"/>. Returns the digests to pin.</summary>
        public static Task<IReadOnlyList<byte[]>> RotateVaultKeysAsync(string vaultPath, char[] adminPassword, SeedPins? pins = null)
            => EditFolderAsync(vaultPath, new VaultFileEdit(adminPassword, static file => file.RotateSeed()), pins);

        /// <summary>Everybody who can open the vault besides the administrator, see <see cref="Users"/>.</summary>
        /// <param name="vaultPath">The vault's folder.</param>
        /// <param name="password">The password of the administrator or of any user.</param>
        /// <param name="pins">See <see cref="LoadUvfVaultAsync(string, char[], string, SeedPins, Microsoft.Extensions.Logging.ILogger)"/>.</param>
        public static async Task<IReadOnlyList<VaultRecipient>> GetVaultUsersAsync(string vaultPath, char[] password, SeedPins? pins = null)
        {
            IStorage storage = await OpenLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            using (storage as IDisposable)
            {
                (StoredVaultFile stored, UvfPayload payload) = await StoredVaultFile.OpenAsync(
                    new VaultFileStore(storage, StorageRoot), password, pins ?? SeedPins.None, expectedRecipient: null, CancellationToken.None).ConfigureAwait(false);
                payload.Dispose();
                return stored.Users;
            }
        }

        #endregion

        private static async Task<IReadOnlyList<byte[]>> EditFolderAsync(string vaultPath, VaultFileEdit edit, SeedPins? pins)
        {
            IStorage storage = await OpenLocalVaultFolderStorageAsync(vaultPath).ConfigureAwait(false);
            using (storage as IDisposable)
            {
                (StoredVaultFile stored, UvfPayload payload) = await StoredVaultFile.EditAsync(
                    new VaultFileStore(storage, StorageRoot), edit, pins ?? SeedPins.None, CancellationToken.None).ConfigureAwait(false);
                payload.Dispose();
                return stored.SeedDigests;
            }
        }
    }
}
