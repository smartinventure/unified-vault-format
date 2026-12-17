// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using UvfLib.Core.Uvf;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>
        /// The code of the last call on this thread that failed, also of one that returns a handle or a string and so
        /// can't return a code. Not reset by calls that succeed.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_last_error_code")]
        public static int GetLastErrorCode() => _lastErrorCode;

        /// <summary>
        /// Copies the seed digests of an open UVF vault, 32 bytes each, into the caller's buffer. <paramref name="count"/>
        /// is in/out: the capacity in digests, then the number of digests. A buffer that is NULL or too small gives
        /// INSUFFICIENT_BUFFER with the number needed.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_seed_digests")]
        public static unsafe int GetSeedDigests(IntPtr vaultHandle, byte* buffer, int* count)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                if (vault is null || count == null)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle or count");
                }

                IReadOnlyList<byte[]> digests = vault.SeedDigests;
                int capacity = *count;
                *count = digests.Count;
                if (buffer == null || capacity < digests.Count)
                {
                    return Fail(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, $"The buffer is too small: {digests.Count} digests");
                }

                for (int i = 0; i < digests.Count; i++)
                {
                    digests[i].CopyTo(new Span<byte>(buffer + (i * UvfSpec.Key32Length), UvfSpec.Key32Length));
                }

                return TITAN_VAULT_SUCCESS;
            }
            catch (InvalidOperationException ex)
            {
                return Fail(TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT, $"Failed to get seed digests: {ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to get seed digests");
            }
        }

        /// <summary>Frees a buffer that the library allocated, such as the seed digests an edit returns. NULL is a no-op.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_free_buffer")]
        public static unsafe void FreeBuffer(byte* buffer)
        {
            if (buffer != null)
            {
                NativeMemory.Free(buffer);
            }
        }
    }
}
