// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>
        /// Limits how long one read of an encrypted file in the storage below an open vault may take, in milliseconds; 0
        /// turns the limit off (the default). See <see cref="VaultManager.SetBackingReadTimeout"/>.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_set_backing_read_timeout")]
        public static int SetBackingReadTimeout(IntPtr vaultHandle, int milliseconds)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                if (vault is null || milliseconds < 0)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle or timeout");
                }

                vault.SetBackingReadTimeout(milliseconds == 0 ? null : TimeSpan.FromMilliseconds(milliseconds));
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to set the read timeout");
            }
        }
    }
}
