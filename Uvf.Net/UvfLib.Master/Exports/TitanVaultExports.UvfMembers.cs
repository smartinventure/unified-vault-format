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
        /// Lists who can open the vault: "admin" first, then every other recipient by user ID, or as "kid:" and its key ID
        /// for one without user ID (added by another application, or with a reserved one) and for two that have the same
        /// user ID. So no two entries are the same. <paramref name="fingerprintsBuffer"/> (may be NULL) gets, at the same
        /// index, the fingerprint of a public key, or NULL for the admin and password users. <paramref name="maxUsers"/> is in/out:
        /// the capacity, then the number of users. A users buffer that is NULL or too small gives INSUFFICIENT_BUFFER with
        /// the number needed, and nothing is allocated. Returns the number written, or a code.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_vault_users")]
        public static unsafe int GetVaultUsers(
            byte* vaultPathBytes, int vaultPathLength,
            byte* passwordBytes, int passwordLength,
            byte* seedPins, int seedPinCount,
            IntPtr* usersBuffer, IntPtr* fingerprintsBuffer, int* maxUsers)
        {
            char[]? password = null;
            try
            {
                string vaultPath = Text(vaultPathBytes, vaultPathLength, "vault path");
                password = Password(passwordBytes, passwordLength, "password");
                SeedPins pins = ReadPins(seedPins, seedPinCount);
                if (maxUsers == null || *maxUsers < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "The capacity is missing");
                }

                IReadOnlyList<VaultRecipient> recipients = VaultManager.GetVaultUsersAsync(vaultPath, password, pins).GetAwaiter().GetResult();
                (string Name, string? Fingerprint)[] users = recipients
                    .Select(user => (user.Name, user.Fingerprint))
                    .Prepend((VaultRecipient.AdminName, null))
                    .ToArray();
                int capacity = *maxUsers;
                *maxUsers = users.Length;
                if (usersBuffer == null || capacity < users.Length)
                {
                    return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"The buffer is too small: {users.Length} users");
                }

                for (int i = 0; i < users.Length; i++)
                {
                    usersBuffer[i] = AllocateUtf8String(users[i].Name);
                    if (fingerprintsBuffer != null)
                    {
                        fingerprintsBuffer[i] = users[i].Fingerprint is { } fingerprint ? AllocateUtf8String(fingerprint) : IntPtr.Zero;
                    }
                }

                return users.Length;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to get vault users");
            }
            finally
            {
                Clear(password);
            }
        }

        /// <summary>
        /// The fingerprint of a P-384 public key (SubjectPublicKeyInfo), the same that titan_vault_get_vault_users shows
        /// for the user with this key: 64 lowercase hex digits. NULL if it is no such key.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_public_key_fingerprint")]
        public static unsafe IntPtr GetPublicKeyFingerprint(byte* publicKeyBytes, int publicKeyLength)
        {
            try
            {
                return AllocateUtf8String(VaultRecipient.FingerprintOf(Bytes(publicKeyBytes, publicKeyLength, "public key")));
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to compute the fingerprint");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Generates a user key pair (P-384): the public key (SubjectPublicKeyInfo) for the admin, and the private key
        /// wrapped with the password for the user. The *BufferSize arguments are in/out; NULL buffers query the sizes.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_generate_user_keypair")]
        public static unsafe int GenerateUserKeyPair(
            byte* passwordBytes, int passwordLength,
            IntPtr publicKeyBuffer, IntPtr publicKeyBufferSize,
            IntPtr privateKeyBuffer, IntPtr privateKeyBufferSize)
        {
            char[]? password = null;
            try
            {
                password = Password(passwordBytes, passwordLength, "password");
                if (publicKeyBufferSize == IntPtr.Zero || privateKeyBufferSize == IntPtr.Zero)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "The buffer sizes are missing");
                }

                var (publicKey, encryptedPrivateKey) = VaultManager.GenerateUserKeyPair(password);
                int publicCapacity = Marshal.ReadInt32(publicKeyBufferSize);
                int privateCapacity = Marshal.ReadInt32(privateKeyBufferSize);
                Marshal.WriteInt32(publicKeyBufferSize, publicKey.Length);
                Marshal.WriteInt32(privateKeyBufferSize, encryptedPrivateKey.Length);
                if (publicKeyBuffer == IntPtr.Zero || privateKeyBuffer == IntPtr.Zero ||
                    publicCapacity < publicKey.Length || privateCapacity < encryptedPrivateKey.Length)
                {
                    return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"Buffer too small (public={publicKey.Length}, private={encryptedPrivateKey.Length})");
                }

                Marshal.Copy(publicKey, 0, publicKeyBuffer, publicKey.Length);
                Marshal.Copy(encryptedPrivateKey, 0, privateKeyBuffer, encryptedPrivateKey.Length);
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to generate user key pair");
            }
            finally
            {
                Clear(password);
            }
        }
    }
}
