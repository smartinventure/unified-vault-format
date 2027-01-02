// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace UvfLib.Master.Exports
{
    /// <summary>
    /// For programs that work on the encrypted files below an open vault, such as a cache that uploads them. Stored paths
    /// begin with "/" and are relative to the folder of the vault.
    /// </summary>
    public static partial class TitanVaultExports
    {
        /// <summary>The longest name, in bytes of UTF-8, that common file systems can show.</summary>
        private const int MaxNameBytes = 255;

        /// <summary>1 if a stored file holds the content of a file, 0 if it belongs to the structure of the vault.</summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_is_stored_file_content")]
        public static unsafe int IsStoredFileContent(byte* storedPathBytes, int storedPathLength)
        {
            try
            {
                return VaultManager.IsStoredFileContent(Text(storedPathBytes, storedPathLength, "stored path")) ? 1 : 0;
            }
            catch (Exception ex)
            {
                return Fail(ex, "Failed to look at the stored path");
            }
        }

        /// <summary>
        /// The stored path for another version of a file, beside it, with a mark before the extension of its name. NULL on
        /// failure, with VAULT_NOT_FOUND if the path is no file of this vault.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_prepare_sibling")]
        public static unsafe IntPtr PrepareSibling(
            IntPtr vaultHandle,
            byte* storedPathBytes, int storedPathLength,
            byte* markBytes, int markLength)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                if (vault is null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                string storedPath = Text(storedPathBytes, storedPathLength, "stored path");
                string mark = Text(markBytes, markLength, "mark");
                string? sibling = vault.PrepareSiblingAsync(storedPath, name => WithMark(name, mark)).GetAwaiter().GetResult();
                if (sibling is null)
                {
                    Fail(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, "The stored path is no file of this vault");
                    return IntPtr.Zero;
                }

                return AllocateUtf8String(sibling);
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to prepare a place for another version");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Where a file of the vault is stored, and what it cannot be found without, as JSON. NULL on failure.
        /// </summary>
        [UnmanagedCallersOnly(EntryPoint = "titan_vault_find_stored_file")]
        public static unsafe IntPtr FindStoredFile(IntPtr vaultHandle, byte* pathBytes, int pathLength)
        {
            try
            {
                VaultManager? vault = GetVault(vaultHandle);
                if (vault is null)
                {
                    Fail(TITAN_VAULT_ERROR_INVALID_PARAMETER, "Invalid vault handle");
                    return IntPtr.Zero;
                }

                StoredFilePlace place = vault.FindStoredFileAsync(Text(pathBytes, pathLength, "path")).GetAwaiter().GetResult();
                return AllocateUtf8String(ToJson(place));
            }
            catch (Exception ex)
            {
                Fail(ex, "Failed to find the stored file");
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Puts the mark before the extension. A name that begins with its only dot has no extension. If the result is too
        /// long for a file system, the part before the mark is cut, never within a character.
        /// </summary>
        private static string WithMark(string name, string mark)
        {
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name[..dot] : name;
            string extension = dot > 0 ? name[dot..] : string.Empty;
            int room = MaxNameBytes - Encoding.UTF8.GetByteCount(mark) - Encoding.UTF8.GetByteCount(extension);
            var kept = new StringBuilder();
            foreach (Rune rune in stem.EnumerateRunes())
            {
                room -= rune.Utf8SequenceLength;
                if (room < 0)
                {
                    break;
                }

                kept.Append(rune.ToString());
            }

            return $"{kept}{mark}{extension}";
        }

        private static string ToJson(StoredFilePlace place)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("storedPath", place.StoredPath);
                json.WriteString("nameFile", place.NameFile);
                json.WriteStartArray("folders");
                foreach (StoredFolderPlace folder in place.Folders)
                {
                    json.WriteStartObject();
                    json.WriteString("contentPath", folder.ContentPath);
                    json.WriteString("backupFile", folder.BackupFile);
                    json.WriteString("nameFile", folder.NameFile);
                    json.WriteString("directoryFile", folder.DirectoryFile);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
    }
}
