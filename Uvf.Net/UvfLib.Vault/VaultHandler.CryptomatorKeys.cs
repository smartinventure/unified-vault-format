// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UvfLib.Core.Api;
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
        /// <exception cref="InvalidCredentialException">The password is wrong.</exception>
        /// <exception cref="InvalidVaultFileException">The masterkey file is damaged.</exception>
        public static PerpetualMasterkey UnlockCryptomatorV8Masterkey(byte[] masterkeyFileContent, byte[] passwordBytes)
        {
            ArgumentNullException.ThrowIfNull(masterkeyFileContent);
            ArgumentNullException.ThrowIfNull(passwordBytes);
            return UnlockCryptomatorMasterkey(masterkeyFileContent, passwordBytes, Array.Empty<byte>());
        }

        /// <summary>The one way to unlock a masterkey file, so that a wrong password is the same exception everywhere.</summary>
        /// <exception cref="ArgumentException">The password is empty.</exception>
        /// <exception cref="InvalidCredentialException">The password is wrong.</exception>
        /// <exception cref="InvalidVaultFileException">The masterkey file is damaged.</exception>
        private static PerpetualMasterkey UnlockCryptomatorMasterkey(byte[] masterkeyFileContent, byte[] passwordBytes, byte[] pepper)
        {
            EnsureNotEmpty(passwordBytes, nameof(passwordBytes));
            try
            {
                return new MasterkeyFileAccess(pepper, CsPrng)
                    .Unlock(MasterkeyFile.FromJson(masterkeyFileContent), Encoding.UTF8.GetString(passwordBytes));
            }
            catch (Exception ex) when (IsDamagedMasterkeyFile(ex))
            {
                throw DamagedMasterkeyFile();
            }
        }

        private static void EnsureNotEmpty(byte[] passwordBytes, string name)
        {
            if (passwordBytes.Length == 0)
            {
                throw new ArgumentException("The password is empty.", name);
            }
        }

        /// <summary>
        /// The kinds <see cref="MasterkeyFileAccess"/> throws for content that is no masterkey file: no JSON, a missing
        /// field, or a value of a wrong length or range.
        /// </summary>
        private static bool IsDamagedMasterkeyFile(Exception error)
            => error is JsonException or IOException or ArgumentException or FormatException;

        private static InvalidVaultFileException DamagedMasterkeyFile()
            => new("masterkey.cryptomator is damaged: it is not a masterkey file of Cryptomator.");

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
