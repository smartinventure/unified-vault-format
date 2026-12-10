// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Common;
using UvfLib.Vault.VaultHelpers;
using CryptographicOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Vault
{
    public sealed partial class VaultHandler
    {
        private const int CryptomatorMasterkeyFileVersion = 999;
        private const int CryptomatorScryptCostParam = 1 << 15;
        private const int JwtPartCount = 3;

        /// <summary>
        /// Unlocks the masterkey of a Cryptomator V8 vault. The caller disposes it.
        /// </summary>
        /// <param name="masterkeyFileContent">The content of <c>masterkey.cryptomator</c></param>
        /// <param name="passwordBytes">Password as UTF-8 encoded bytes</param>
        /// <exception cref="UnauthorizedAccessException">The password is wrong.</exception>
        public static PerpetualMasterkey UnlockCryptomatorV8Masterkey(byte[] masterkeyFileContent, byte[] passwordBytes)
        {
            ArgumentNullException.ThrowIfNull(masterkeyFileContent);
            ArgumentNullException.ThrowIfNull(passwordBytes);
            var keyAccessor = new MasterkeyFileAccess(Array.Empty<byte>(), CsPrng);
            try
            {
                return keyAccessor.Unlock(MasterkeyFile.FromJson(masterkeyFileContent), Encoding.UTF8.GetString(passwordBytes));
            }
            catch (UvfLib.Core.Api.InvalidCredentialException ex)
            {
                throw new UnauthorizedAccessException("The password does not unlock this vault.", ex);
            }
        }

        /// <summary>
        /// Creates the content of a <c>masterkey.cryptomator</c> that holds <paramref name="masterkey"/>
        /// under a new password, in the form Cryptomator itself writes.
        /// </summary>
        public static byte[] CreateCryptomatorV8MasterkeyFileContent(PerpetualMasterkey masterkey, byte[] passwordBytes)
        {
            ArgumentNullException.ThrowIfNull(masterkey);
            ArgumentNullException.ThrowIfNull(passwordBytes);
            var keyAccessor = new MasterkeyFileAccess(Array.Empty<byte>(), CsPrng);
            MasterkeyFile locked = keyAccessor.Lock(masterkey, Encoding.UTF8.GetString(passwordBytes), CryptomatorMasterkeyFileVersion, CryptomatorScryptCostParam);
            return VaultKeyHelper.SerializeForCryptomator(locked);
        }

        /// <summary>
        /// Whether <c>vault.cryptomator</c> was signed with <paramref name="masterkey"/>, which tells
        /// whether the masterkey belongs to that vault.
        /// </summary>
        public static bool IsCryptomatorV8VaultConfigSignedBy(byte[] vaultConfigContent, PerpetualMasterkey masterkey)
        {
            ArgumentNullException.ThrowIfNull(vaultConfigContent);
            ArgumentNullException.ThrowIfNull(masterkey);
            string[] parts = Encoding.UTF8.GetString(vaultConfigContent).Trim().Split('.');
            if (parts.Length != JwtPartCount)
            {
                return false;
            }

            byte[] signature;
            try
            {
                signature = Jose.Base64Url.Decode(parts[2]);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                return false;
            }

            byte[] signingKey = masterkey.GetRaw();
            try
            {
                byte[] expected = HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
                return CryptographicOperations.FixedTimeEquals(expected, signature);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(signingKey);
            }
        }
    }
}
