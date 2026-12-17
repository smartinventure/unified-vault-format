// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Globalization;
using System.Text;

namespace UvfLib.Master
{
    /// <summary>
    /// Formats a recovery key as a small text document to download, print or keep in a password
    /// manager: what the key is for, how to keep it, and the words numbered in rows.
    /// </summary>
    public static class RecoveryKeyDocument
    {
        /// <summary>A file name suggestion for the downloaded document.</summary>
        public const string SuggestedFileExtension = ".recovery-key.txt";

        private const int WordsPerRow = 4;
        private const int ColumnWidth = 16;
        private const int MaximumVaultNameLength = 100;
        private const string LineBreak = "\r\n";

        /// <summary>
        /// Builds the document text.
        /// </summary>
        /// <param name="vaultName">A name the user recognizes the vault by</param>
        /// <param name="recoveryKey">The recovery key words from <see cref="VaultManager.CreateRecoveryKeyAsync(StorageLib.Abstractions.IStorage, string, char[], CancellationToken)"/></param>
        /// <param name="createdAt">When the key was created</param>
        public static string Create(string vaultName, string recoveryKey, DateTimeOffset createdAt)
        {
            ArgumentNullException.ThrowIfNull(recoveryKey);
            string[] words = recoveryKey.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                throw new ArgumentException("The recovery key is empty.", nameof(recoveryKey));
            }

            var text = new StringBuilder();
            text.Append("Recovery key for the encrypted vault \"").Append(CleanName(vaultName)).Append('"').Append(LineBreak);
            text.Append("Created ").Append(createdAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(LineBreak).Append(LineBreak);
            text.Append("Keep this key in a safe place, for example printed in a drawer or in a password manager.").Append(LineBreak);
            text.Append("- With it you can open the vault again and choose a new password if you forget the password").Append(LineBreak);
            text.Append("  or if the vault's key file (vault.uvf or masterkey.cryptomator) is damaged or deleted.").Append(LineBreak);
            text.Append("- Anyone who has this key can read the files in the vault. Do not store it next to the vault.").Append(LineBreak);
            text.Append("- UVF vault (vault.uvf): every password change, user removal, key rotation or recovery adds a new").Append(LineBreak);
            text.Append("  key for the files created from then on, and this recovery key does not contain it. Create a new").Append(LineBreak);
            text.Append("  recovery key after each of these changes and destroy the old one.").Append(LineBreak);
            text.Append("- Recovery keys of UVF vaults created with this software before version 2.0 cannot be used.").Append(LineBreak);
            text.Append("- The key of a Cryptomator vault also works in Cryptomator's \"Recover vault\".").Append(LineBreak).Append(LineBreak);

            for (int i = 0; i < words.Length; i++)
            {
                string cell = $"{i + 1,3}. {words[i]}";
                bool isLastInRow = (i + 1) % WordsPerRow == 0 || i == words.Length - 1;
                text.Append(isLastInRow ? cell : cell.PadRight(ColumnWidth));
                if (isLastInRow)
                {
                    text.Append(LineBreak);
                }
            }

            return text.ToString();
        }

        private static string CleanName(string? vaultName)
        {
            string cleaned = new string((vaultName ?? string.Empty).Where(c => !char.IsControl(c) && c != '"').ToArray()).Trim();
            if (cleaned.Length == 0)
            {
                return "vault";
            }

            return cleaned.Length > MaximumVaultNameLength ? cleaned[..MaximumVaultNameLength] : cleaned;
        }
    }
}
