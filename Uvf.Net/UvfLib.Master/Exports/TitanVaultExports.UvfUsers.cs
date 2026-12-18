// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using UvfLib.Core.Jwe;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        // Every function here opens vault.uvf with the seed pins and, if it changes the file, hands back the digests to
        // pin from then on (see Edit). A vault that is open at the same time has to be loaded again afterwards.

        /// <summary>
        /// Lets a user open the vault with a password (requires the admin password). The user ID is stored unencrypted in
        /// vault.uvf: use a random, opaque one (for example a UUID), not a name or e-mail address.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_add_user")]
        public static unsafe int AddUserToVault(
            byte* vaultPathBytes, int vaultPathLength,
            byte* adminPasswordBytes, int adminPasswordLength,
            byte* newUserIdBytes, int newUserIdLength,
            byte* newUserPasswordBytes, int newUserPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? admin = null, user = null;
            try
            {
                return Edit("Failed to add user", seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    admin = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                    string userId = Text(newUserIdBytes, newUserIdLength, "user ID");
                    user = Password(newUserPasswordBytes, newUserPasswordLength, "user password");
                    return VaultManager.AddUserToVaultAsync(vaultPath, admin, userId, user, pins);
                });
            }
            finally
            {
                Clear(admin);
                Clear(user);
            }
        }

        /// <summary>
        /// Lets a user open the vault with a key pair; the user's password is not needed. The user ID is stored unencrypted
        /// in vault.uvf: use a random, opaque one (for example a UUID), not a name or e-mail address.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_add_user_by_public_key")]
        public static unsafe int AddUserByPublicKey(
            byte* vaultPathBytes, int vaultPathLength,
            byte* adminPasswordBytes, int adminPasswordLength,
            byte* userIdBytes, int userIdLength,
            byte* publicKeyBytes, int publicKeyLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? admin = null;
            try
            {
                return Edit("Failed to add user by public key", seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    admin = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                    string userId = Text(userIdBytes, userIdLength, "user ID");
                    byte[] publicKey = Bytes(publicKeyBytes, publicKeyLength, "public key");
                    return VaultManager.AddPublicKeyUserAsync(vaultPath, admin, userId, publicKey, pins);
                });
            }
            finally
            {
                Clear(admin);
            }
        }

        /// <summary>
        /// Removes a user and adds a seed (requires the admin password). The name is a user ID, or a name that
        /// titan_vault_get_vault_users gives, "kid:" and a key ID, for a recipient without user ID.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_remove_user")]
        public static unsafe int RemoveUserFromVault(
            byte* vaultPathBytes, int vaultPathLength,
            byte* adminPasswordBytes, int adminPasswordLength,
            byte* userIdToRemoveBytes, int userIdToRemoveLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? admin = null;
            try
            {
                return Edit("Failed to remove user", seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    admin = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                    string userId = Text(userIdToRemoveBytes, userIdToRemoveLength, "user ID");
                    return userId.StartsWith(VaultRecipient.KeyIdNamePrefix, StringComparison.Ordinal)
                        ? VaultManager.RemoveRecipientFromVaultAsync(vaultPath, admin, userId[VaultRecipient.KeyIdNamePrefix.Length..], pins)
                        : VaultManager.RemoveUserFromVaultAsync(vaultPath, admin, userId, pins);
                });
            }
            finally
            {
                Clear(admin);
            }
        }

        /// <summary>Gives a password user a new password and adds a seed (requires the admin password).</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_change_uvf_user_password")]
        public static unsafe int ChangeUvfUserPassword(
            byte* vaultPathBytes, int vaultPathLength,
            byte* adminPasswordBytes, int adminPasswordLength,
            byte* userIdBytes, int userIdLength,
            byte* newUserPasswordBytes, int newUserPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? admin = null, user = null;
            try
            {
                return Edit("Failed to change user password", seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    admin = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                    string userId = Text(userIdBytes, userIdLength, "user ID");
                    user = Password(newUserPasswordBytes, newUserPasswordLength, "new user password");
                    return VaultManager.ChangeUvfUserPasswordAsync(vaultPath, admin, userId, user, pins);
                });
            }
            finally
            {
                Clear(admin);
                Clear(user);
            }
        }

        /// <summary>
        /// Runs a change of vault.uvf: resets the out parameters, reads the pins, and hands the new digests to the caller.
        /// </summary>
        private static unsafe int Edit(
            string operation, byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount,
            Func<SeedPins, Task<IReadOnlyList<byte[]>>> edit)
        {
            ResetDigests(newSeedDigests, newSeedDigestCount);
            try
            {
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                return WriteDigests(edit(pins).GetAwaiter().GetResult(), newSeedDigests, newSeedDigestCount);
            }
            catch (Exception ex)
            {
                return Fail(ex, operation);
            }
        }
    }
}
