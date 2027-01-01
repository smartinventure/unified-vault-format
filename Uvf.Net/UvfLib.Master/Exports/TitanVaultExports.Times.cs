// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using StorageLib.Abstractions;
using StorageLib.Streaming;

namespace UvfLib.Master.Exports
{
    /// <summary>
    /// The times of files and directories. The unit is 100 nanoseconds since 1970-01-01 UTC, negative before: as exact as
    /// Windows, so that programs which compare times find the one they set.
    /// </summary>
    public static partial class TitanVaultExports
    {
        /// <summary>Sets when a file or directory was last accessed and modified.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_set_times")]
        public static int SetTimes(IntPtr vaultHandle, IntPtr pathBytes, int pathLength, long accessed, long modified)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                string? path = GetUtf8String(pathBytes, pathLength);
                if (vault is null || string.IsNullOrEmpty(path) || ToDateTime(accessed) is not { } access || ToDateTime(modified) is not { } modification)
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle, path or time");
                }

                ((IStreamStorage)vault).SetTimesAsync(path, access, modification).GetAwaiter().GetResult();
                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to set the times");
            }
        }

        /// <summary>Gives the size and the modification time of a file or directory, and which of both it is.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_get_entry_info")]
        public static unsafe int GetEntryInfo(IntPtr vaultHandle, IntPtr pathBytes, int pathLength, long* size, long* modified, int* isDirectory)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                string? path = GetUtf8String(pathBytes, pathLength);
                if (vault is null || string.IsNullOrEmpty(path))
                {
                    return Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle or path");
                }

                FileObject info = vault.GetFileInfoAsync(path).GetAwaiter().GetResult();
                if (size is not null)
                {
                    *size = info.Size;
                }

                if (modified is not null)
                {
                    *modified = FromDateTime(info.LastModified);
                }

                if (isDirectory is not null)
                {
                    *isDirectory = info.IsDirectory ? 1 : 0;
                }

                return TITAN_VAULT_SUCCESS;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to get the entry's information");
            }
        }

        private static DateTime? ToDateTime(long time)
            => time >= DateTime.MinValue.Ticks - DateTime.UnixEpoch.Ticks && time <= DateTime.MaxValue.Ticks - DateTime.UnixEpoch.Ticks
                ? DateTime.UnixEpoch.AddTicks(time)
                : null;

        /// <summary>0 for a time the storage does not know.</summary>
        private static long FromDateTime(DateTime time)
            => time == default ? 0 : time.ToUniversalTime().Ticks - DateTime.UnixEpoch.Ticks;
    }
}
