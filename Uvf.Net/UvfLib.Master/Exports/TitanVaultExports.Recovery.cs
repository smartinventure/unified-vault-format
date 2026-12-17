// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>
        /// Creates the recovery key of the vault in a folder, UVF or Cryptomator, as words separated by single spaces.
        /// The pins are used for a UVF vault. NULL on failure. Free the result with titan_vault_free_string, which also
        /// overwrites it.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_create_recovery_key")]
        public static unsafe IntPtr CreateRecoveryKey(
            byte* vaultPathBytes, int vaultPathLength,
            byte* passwordBytes, int passwordLength,
            byte* seedPins, int seedPinCount)
        {
            char[]? password = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                password = Password(passwordBytes, passwordLength, "password");
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                IStorage storage = OpenFolder(vaultPath);
                using (storage as IDisposable)
                {
                    return AllocateUtf8String(VaultManager.CreateRecoveryKeyAsync(storage, VaultManager.StorageRoot, password, CancellationToken.None, pins)
                        .GetAwaiter().GetResult());
                }
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to create the recovery key");
                return IntPtr.Zero;
            }
            finally
            {
                Clear(password);
            }
        }

        /// <summary>
        /// Gives a UVF vault a new admin password from its recovery key, also if vault.uvf is missing or damaged. Only the
        /// administrator remains. Returns the NEW recovery key, which the caller must show: the old one is outdated now.
        /// NULL on failure (INVALID_RECOVERY_KEY, RECOVERY_KEY_OUTDATED, VAULT_FILE_CHANGED, ...). Free the result with
        /// titan_vault_free_string.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_recover_uvf_vault")]
        public static unsafe IntPtr RecoverUvfVault(
            byte* vaultPathBytes, int vaultPathLength,
            byte* recoveryKeyBytes, int recoveryKeyLength,
            byte* newPasswordBytes, int newPasswordLength,
            byte* seedPins, int seedPinCount)
        {
            char[]? newPassword = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                // A string, not characters to clear: RecoverUvfVaultAsync takes the words as a string and parses them.
                string recoveryKey = Text(recoveryKeyBytes, recoveryKeyLength, "recovery key");
                newPassword = Password(newPasswordBytes, newPasswordLength, "new password");
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                IStorage storage = OpenFolder(vaultPath);
                using (storage as IDisposable)
                {
                    return AllocateUtf8String(VaultManager.RecoverUvfVaultAsync(storage, VaultManager.StorageRoot, recoveryKey, newPassword, CancellationToken.None, pins)
                        .GetAwaiter().GetResult());
                }
            }
            catch (Exception ex)
            {
                Fail(AbiErrorCodes.OfRecovery(ex), $"Failed to recover the vault: {AbiErrorCodes.MessageOf(ex)}");
                return IntPtr.Zero;
            }
            finally
            {
                Clear(newPassword);
            }
        }

        /// <summary>Deletes a directory only if it is empty, like rmdir; see titan_vault_delete_directory for the other.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_delete_empty_directory")]
        public static unsafe int DeleteEmptyDirectory(IntPtr vaultHandle, byte* directoryPathBytes, int directoryPathLength)
        {
            try
            {
                VaultManager vault = GetVault(vaultHandle) ?? throw new ArgumentException("Invalid vault handle", nameof(vaultHandle));
                string path = Text(directoryPathBytes, directoryPathLength, "directory path");
                vault.DeleteEmptyDirectoryAsync(path).GetAwaiter().GetResult();
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to delete directory");
            }
        }

        private static IStorage OpenFolder(string vaultPath)
            => StorageFactory.CreateInitializedLocalStorageAsync(Path.GetFullPath(vaultPath)).GetAwaiter().GetResult();
    }
}
