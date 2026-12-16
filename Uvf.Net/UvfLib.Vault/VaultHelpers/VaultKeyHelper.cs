// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.



using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UvfLib.Core.Common;
using UvfLib.Core.Api;
using UvfLib.Core.V3; // For UVFMasterkeyImpl

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Provides helper methods for vault key management (creation, password changes).
    /// </summary>
    internal static class VaultKeyHelper
    {
        // private static readonly RandomNumberGenerator CsPrng = RandomNumberGenerator.Create(); // Not used if key gen is in UVFMasterkeyImpl

        /// <summary>
        /// Creates the encrypted master key file content for a new vault.
        /// </summary>
        public static byte[] CreateNewVaultKeyFileContentInternal(byte[] passwordBytes, byte[]? pepper)
        {
            if (passwordBytes == null) throw new ArgumentNullException(nameof(passwordBytes));
            
            // For Cryptomator V8, we need to create a traditional JSON masterkey file, not JWE
            // Use MasterkeyFileAccess to create the proper format
            try
            {
                // TODO: Update MasterkeyFileAccess.CreateFromPassphrase to use byte[] passwords
                string passwordString = System.Text.Encoding.UTF8.GetString(passwordBytes);
                MasterkeyFile masterkeyFile;
                try
                {
                    masterkeyFile = MasterkeyFileAccess.CreateFromPassphrase(passwordString);
                }
                finally
                {
                    // Clear temporary string from memory (best effort)
                    passwordString = null;
                }

                return SerializeForCryptomator(masterkeyFile);
            }
            catch (Exception ex)
            {
                throw new CryptoException("Failed to create Cryptomator V8 vault file content", ex);
            }
        }

        /// <summary>
        /// Writes a masterkey file with only the fields Cryptomator expects; it rejects files that
        /// carry the UVF-specific fields as well.
        /// </summary>
        public static byte[] SerializeForCryptomator(MasterkeyFile masterkeyFile)
        {
            var cryptomatorMasterkey = new CryptomatorMasterkeyFile
            {
                Version = masterkeyFile.Version,
                ScryptSalt = Convert.ToBase64String(masterkeyFile.ScryptSalt!),
                ScryptCostParam = masterkeyFile.ScryptCostParam,
                ScryptBlockSize = masterkeyFile.ScryptBlockSize,
                PrimaryMasterKey = Convert.ToBase64String(masterkeyFile.EncMasterKey!),
                HmacMasterKey = Convert.ToBase64String(masterkeyFile.MacMasterKey!),
                VersionMac = Convert.ToBase64String(masterkeyFile.VersionMac!)
            };

            return JsonSerializer.SerializeToUtf8Bytes(cryptomatorMasterkey, UvfLib.Core.Common.UvfJsonContext.Default.CryptomatorMasterkeyFile);
        }
    }
}
