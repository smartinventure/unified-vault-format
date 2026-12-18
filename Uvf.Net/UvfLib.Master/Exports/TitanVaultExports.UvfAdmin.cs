// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using UvfLib.Core.Jwe;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>
        /// Changes the admin password and adds a seed. All users keep their access. For an admin password that somebody
        /// else may know, use titan_vault_replace_compromised_uvf_admin_password.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_change_uvf_admin_password")]
        public static unsafe int ChangeUvfAdminPassword(
            byte* vaultPathBytes, int vaultPathLength,
            byte* oldPasswordBytes, int oldPasswordLength,
            byte* newPasswordBytes, int newPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
            => ChangeAdminPassword(
                VaultManager.ChangeUvfAdminPasswordAsync, "Failed to change admin password",
                vaultPathBytes, vaultPathLength, oldPasswordBytes, oldPasswordLength, newPasswordBytes, newPasswordLength,
                seedPins, seedPinCount, newSeedDigests, newSeedDigestCount);

        /// <summary>
        /// Changes an admin password that somebody else may know, adds a seed and removes every password user: whoever
        /// had the old admin password could have copied their keys. Users with key pairs stay.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_replace_compromised_uvf_admin_password")]
        public static unsafe int ReplaceCompromisedUvfAdminPassword(
            byte* vaultPathBytes, int vaultPathLength,
            byte* oldPasswordBytes, int oldPasswordLength,
            byte* newPasswordBytes, int newPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
            => ChangeAdminPassword(
                VaultManager.ReplaceCompromisedUvfAdminPasswordAsync, "Failed to replace admin password",
                vaultPathBytes, vaultPathLength, oldPasswordBytes, oldPasswordLength, newPasswordBytes, newPasswordLength,
                seedPins, seedPinCount, newSeedDigests, newSeedDigestCount);

        /// <summary>Adds a seed, which the vault uses for new files from then on (requires the admin password).</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_rotate_keys")]
        public static unsafe int RotateVaultKeys(
            byte* vaultPathBytes, int vaultPathLength,
            byte* adminPasswordBytes, int adminPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? admin = null;
            try
            {
                return Edit("Failed to rotate keys", seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    admin = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                    return VaultManager.RotateVaultKeysAsync(vaultPath, admin, pins);
                });
            }
            finally
            {
                Clear(admin);
            }
        }

        private static unsafe int ChangeAdminPassword(
            Func<string, char[], char[], SeedPins?, Task<IReadOnlyList<byte[]>>> change, string operation,
            byte* vaultPathBytes, int vaultPathLength,
            byte* oldPasswordBytes, int oldPasswordLength,
            byte* newPasswordBytes, int newPasswordLength,
            byte* seedPins, int seedPinCount, byte** newSeedDigests, int* newSeedDigestCount)
        {
            char[]? current = null, next = null;
            try
            {
                return Edit(operation, seedPins, seedPinCount, newSeedDigests, newSeedDigestCount, pins =>
                {
                    string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                    current = Password(oldPasswordBytes, oldPasswordLength, "current admin password");
                    next = Password(newPasswordBytes, newPasswordLength, "new admin password");
                    return change(vaultPath, current, next, pins);
                });
            }
            finally
            {
                Clear(current);
                Clear(next);
            }
        }
    }
}
