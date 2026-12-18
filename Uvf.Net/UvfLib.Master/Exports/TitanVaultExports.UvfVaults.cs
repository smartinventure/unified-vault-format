// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Core.Uvf;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>
        /// Creates a UVF vault (spec version 2) with only the administrator. <paramref name="nameShorteningThreshold"/>: 0 for
        /// the recommended 220, -1 for no shortening, otherwise at least 46. Load the vault afterwards and store its seed
        /// digests.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_create_uvf_vault")]
        public static unsafe int CreateUvfVault(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* adminPasswordBytes,
            int adminPasswordLength,
            int nameShorteningThreshold,
            int kdfMethod,
            int kdfIterations)
        {
            char[]? adminPassword = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                adminPassword = Password(adminPasswordBytes, adminPasswordLength, "admin password");
                var options = UvfVaultOptions.Default with
                {
                    NameShorteningThreshold = ToThreshold(nameShorteningThreshold),
                    Kdf = ToKdf(kdfMethod, kdfIterations),
                };
                using VaultManager vault = VaultManager.CreateUvfVaultAsync(vaultPath, adminPassword, options).GetAwaiter().GetResult();
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to create UVF vault");
            }
            finally
            {
                Clear(adminPassword);
            }
        }

        /// <summary>Opens a UVF vault with a password. Returns a vault handle, or zero; see titan_vault_get_last_error_code.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_load_uvf_vault")]
        public static unsafe IntPtr LoadUvfVault(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* userPasswordBytes,
            int userPasswordLength,
            byte* userIdBytes,
            int userIdLength,
            byte* seedPins,
            int seedPinCount)
        {
            char[]? password = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                password = Password(userPasswordBytes, userPasswordLength, "password");
                string? userId = OptionalText(userIdBytes, userIdLength, "user ID");
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                return CreateHandle(VaultManager.LoadUvfVaultAsync(vaultPath, password, userId, pins).GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to load UVF vault");
                return IntPtr.Zero;
            }
            finally
            {
                Clear(password);
            }
        }

        /// <summary>
        /// Opens a UVF vault with a user's private key, as titan_vault_generate_user_keypair writes it. Returns a vault
        /// handle, or zero; a wrong key password gives INVALID_PASSWORD.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_load_uvf_vault_with_key")]
        public static unsafe IntPtr LoadUvfVaultWithKey(
            byte* vaultPathBytes,
            int vaultPathLength,
            byte* encryptedPrivateKeyBytes,
            int encryptedPrivateKeyLength,
            byte* keyPasswordBytes,
            int keyPasswordLength,
            byte* userIdBytes,
            int userIdLength,
            byte* seedPins,
            int seedPinCount)
        {
            char[]? keyPassword = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                byte[] encryptedKey = Bytes(encryptedPrivateKeyBytes, encryptedPrivateKeyLength, "private key");
                keyPassword = Password(keyPasswordBytes, keyPasswordLength, "key password");
                string? userId = OptionalText(userIdBytes, userIdLength, "user ID");
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                using ECDiffieHellman? key = TryImportKey(encryptedKey, keyPassword);
                if (key is null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PASSWORD, "Invalid private key or key password");
                    return IntPtr.Zero;
                }

                return CreateHandle(VaultManager.LoadUvfVaultWithKeyAsync(vaultPath, key, userId, pins).GetAwaiter().GetResult());
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to load UVF vault with key");
                return IntPtr.Zero;
            }
            finally
            {
                Clear(keyPassword);
            }
        }

        private static ECDiffieHellman? TryImportKey(byte[] encryptedKey, char[] keyPassword)
        {
            try
            {
                return EcdhKeyMaterial.ImportEncryptedPrivateKey(encryptedKey, keyPassword);
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        /// <exception cref="ArgumentException">The value is neither 0, -1 nor allowed by the specification.</exception>
        private static int ToThreshold(int argument) => argument switch
        {
            TITAN_VAULT_NAME_SHORTENING_RECOMMENDED => UvfSpec.DefaultNameShorteningThreshold,
            TITAN_VAULT_NAME_SHORTENING_OFF => UvfSpec.NameShorteningDisabled,
            >= UvfSpec.MinNameShorteningThreshold => argument,
            _ => throw new ArgumentException(
                $"The name shortening threshold is 0 (recommended), -1 (off) or at least {UvfSpec.MinNameShorteningThreshold}.",
                nameof(argument)),
        };

        /// <exception cref="ArgumentException">The method is unknown.</exception>
        private static KeyDerivationParameters ToKdf(int kdfMethod, int kdfIterations) => kdfMethod switch
        {
            TITAN_VAULT_KDF_PBKDF2 => KeyDerivationParameters.Pbkdf2(kdfIterations == 0 ? Pbes2Parameters.DefaultIterations : kdfIterations),
            TITAN_VAULT_KDF_SCRYPT => KeyDerivationParameters.Scrypt(),
            _ => throw new ArgumentException($"Unknown key derivation method {kdfMethod}.", nameof(kdfMethod)),
        };
    }
}
