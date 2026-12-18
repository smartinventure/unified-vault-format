// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Security.Cryptography;
using System.Text;

namespace UvfLib.Core.Common
{
    /// <summary>
    /// EC (P-384) key pairs of public-key vault users.
    /// <para>
    /// Private keys are exported as PKCS#8 encrypted with a password (PBKDF2-SHA256, AES-256-GCM); public
    /// keys as SubjectPublicKeyInfo. Both use standard, AOT-safe .NET crypto APIs.
    /// </para>
    /// </summary>
    public static class EcdhKeyMaterial
    {
        /// <summary>The curve used for user key pairs.</summary>
        public const string CurveName = "P-384";

        /// <summary>Generates a fresh P-384 key pair for a user.</summary>
        public static ECDiffieHellman GenerateKeyPair() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);

        /// <summary>Exports the public key as SubjectPublicKeyInfo (DER).</summary>
        public static byte[] ExportPublicKey(ECDiffieHellman key) => key.ExportSubjectPublicKeyInfo();

        /// <summary>Imports a SubjectPublicKeyInfo (DER) public key. The returned instance must be disposed.</summary>
        public static ECDiffieHellman ImportPublicKey(byte[] subjectPublicKeyInfo)
        {
            var ecdh = ECDiffieHellman.Create();
            ecdh.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out _);
            return ecdh;
        }

        // Private keys are wrapped with a PORTABLE scheme — PBKDF2-HMAC-SHA256 -> AES-256-GCM over the
        // plain PKCS#8 bytes — rather than the platform's encrypted-PKCS#8 (PBES2). The platform PBES2
        // path is NOT reliable across runtimes/AOT targets: a blob exported on Windows (CNG) fails to
        // import on Linux/macOS (OpenSSL) with "EncryptedPrivateKeyInfo ... password may be incorrect".
        // AES-GCM + PBKDF2 are the same primitives the vault content layer uses, so they round-trip on
        // every platform. Container: magic(5) || salt(16) || nonce(12) || tag(16) || ciphertext.
        // The last byte of the magic is the version; version 1 had 210,000 iterations and is no longer read.
        private static readonly byte[] KeyWrapMagic = { (byte)'U', (byte)'V', (byte)'F', (byte)'K', 0x02 };
        private const int WrapSaltLen = 16, WrapNonceLen = 12, WrapTagLen = 16, WrapKeyLen = 32, WrapIterations = 600_000;

        /// <summary>Exports the private key as a password-wrapped blob (PBKDF2-SHA256 → AES-256-GCM over plain PKCS#8).</summary>
        public static byte[] ExportEncryptedPrivateKey(ECDiffieHellman key, char[] password)
        {
            byte[] pkcs8 = key.ExportPkcs8PrivateKey();
            byte[] pw = Encoding.UTF8.GetBytes(password);
            byte[] salt = RandomNumberGenerator.GetBytes(WrapSaltLen);
            byte[] nonce = RandomNumberGenerator.GetBytes(WrapNonceLen);
            byte[]? dek = null;
            try
            {
                dek = Rfc2898DeriveBytes.Pbkdf2(pw, salt, WrapIterations, HashAlgorithmName.SHA256, WrapKeyLen);
                byte[] cipher = new byte[pkcs8.Length];
                byte[] tag = new byte[WrapTagLen];
                using (var gcm = new AesGcm(dek, WrapTagLen))
                {
                    gcm.Encrypt(nonce, pkcs8, cipher, tag);
                }
                byte[] outBuf = new byte[KeyWrapMagic.Length + WrapSaltLen + WrapNonceLen + WrapTagLen + cipher.Length];
                int o = 0;
                Buffer.BlockCopy(KeyWrapMagic, 0, outBuf, o, KeyWrapMagic.Length); o += KeyWrapMagic.Length;
                Buffer.BlockCopy(salt, 0, outBuf, o, WrapSaltLen); o += WrapSaltLen;
                Buffer.BlockCopy(nonce, 0, outBuf, o, WrapNonceLen); o += WrapNonceLen;
                Buffer.BlockCopy(tag, 0, outBuf, o, WrapTagLen); o += WrapTagLen;
                Buffer.BlockCopy(cipher, 0, outBuf, o, cipher.Length);
                return outBuf;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
                CryptographicOperations.ZeroMemory(pw);
                if (dek != null) CryptographicOperations.ZeroMemory(dek);
            }
        }

        /// <summary>Imports a private key wrapped by <see cref="ExportEncryptedPrivateKey"/>. The returned instance must be disposed.</summary>
        /// <exception cref="CryptographicException">The data has another format, or the password is wrong.</exception>
        public static ECDiffieHellman ImportEncryptedPrivateKey(byte[] encrypted, char[] password)
        {
            if (encrypted.Length < KeyWrapMagic.Length + WrapSaltLen + WrapNonceLen + WrapTagLen ||
                !encrypted.AsSpan(0, KeyWrapMagic.Length).SequenceEqual(KeyWrapMagic))
            {
                throw new CryptographicException("The data is not a private key file of a supported version.");
            }

            int o = KeyWrapMagic.Length;
            byte[] salt = encrypted[o..(o + WrapSaltLen)]; o += WrapSaltLen;
            byte[] nonce = encrypted[o..(o + WrapNonceLen)]; o += WrapNonceLen;
            byte[] tag = encrypted[o..(o + WrapTagLen)]; o += WrapTagLen;
            byte[] cipher = encrypted[o..];
            byte[] pw = Encoding.UTF8.GetBytes(password);
            byte[] pkcs8 = new byte[cipher.Length];
            byte[]? dek = null;
            try
            {
                dek = Rfc2898DeriveBytes.Pbkdf2(pw, salt, WrapIterations, HashAlgorithmName.SHA256, WrapKeyLen);
                using (var gcm = new AesGcm(dek, WrapTagLen))
                {
                    gcm.Decrypt(nonce, cipher, tag, pkcs8);
                }
                var ecdh = ECDiffieHellman.Create();
                ecdh.ImportPkcs8PrivateKey(pkcs8, out _);
                return ecdh;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
                CryptographicOperations.ZeroMemory(pw);
                if (dek != null) CryptographicOperations.ZeroMemory(dek);
            }
        }
    }
}
