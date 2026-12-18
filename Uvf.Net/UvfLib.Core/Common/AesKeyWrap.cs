// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Zeroing = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Common
{
    /// <summary>
    /// The AES Key Wrap algorithm of RFC 3394, on .NET's AES. The key encryption key goes only into an AES object that
    /// is disposed at the end of each call (.NET clears its copy of the key then), and every work buffer is wiped.
    /// BouncyCastle, used before, kept a copy of the key and its round keys that were never wiped.
    /// </summary>
    public static class AesKeyWrap
    {
        private const int SemiblockLength = 8;
        private const int BlockLength = 2 * SemiblockLength;
        private const int Rounds = 6;

        // RFC 3394, 2.2.3.1: the default initial value.
        private const ulong DefaultIv = 0xA6A6A6A6A6A6A6A6;

        /// <summary>
        /// Wraps a key using the AES Key Wrap algorithm.
        /// </summary>
        /// <param name="kek">The Key Encryption Key (KEK): 16, 24 or 32 bytes</param>
        /// <param name="keyToWrap">The key to wrap</param>
        /// <returns>The wrapped key</returns>
        /// <exception cref="ArgumentNullException">If kek or keyToWrap is null</exception>
        /// <exception cref="ArgumentException">If keyToWrap is empty or its length is not a multiple of 8 bytes</exception>
        /// <exception cref="CryptographicException">If the KEK does not have the length of an AES key</exception>
        public static byte[] Wrap(byte[] kek, byte[] keyToWrap)
        {
            if (kek == null) throw new ArgumentNullException(nameof(kek));
            if (keyToWrap == null) throw new ArgumentNullException(nameof(keyToWrap));
            if (keyToWrap.Length == 0 || keyToWrap.Length % SemiblockLength != 0)
            {
                throw new ArgumentException("Key to wrap must be a multiple of 8 bytes", nameof(keyToWrap));
            }

            using Aes aes = CreateAes(kek);
            byte[] output = new byte[keyToWrap.Length + SemiblockLength];
            BinaryPrimitives.WriteUInt64BigEndian(output, DefaultIv);
            keyToWrap.CopyTo(output, SemiblockLength);
            int n = keyToWrap.Length / SemiblockLength;
            if (n == 1)
            {
                // One semiblock is one AES block, as in BouncyCastle, which this replaces.
                aes.EncryptEcb(output, output, PaddingMode.None);
                return output;
            }

            Span<byte> block = stackalloc byte[BlockLength];
            try
            {
                for (int j = 0; j < Rounds; j++)
                {
                    for (int i = 1; i <= n; i++)
                    {
                        Span<byte> r = output.AsSpan(i * SemiblockLength, SemiblockLength);
                        output.AsSpan(0, SemiblockLength).CopyTo(block);
                        r.CopyTo(block[SemiblockLength..]);
                        aes.EncryptEcb(block, block, PaddingMode.None);
                        ulong a = BinaryPrimitives.ReadUInt64BigEndian(block) ^ (ulong)((n * j) + i);
                        BinaryPrimitives.WriteUInt64BigEndian(output, a);
                        block[SemiblockLength..].CopyTo(r);
                    }
                }

                return output;
            }
            finally
            {
                Zeroing.ZeroMemory(block);
            }
        }

        /// <summary>
        /// Unwraps a key using the AES Key Wrap algorithm.
        /// </summary>
        /// <param name="kek">The Key Encryption Key (KEK): 16, 24 or 32 bytes</param>
        /// <param name="wrappedKey">The wrapped key</param>
        /// <returns>The unwrapped key</returns>
        /// <exception cref="ArgumentNullException">If kek or wrappedKey is null</exception>
        /// <exception cref="ArgumentException">If wrappedKey length is not at least 16 bytes or not a multiple of 8 bytes</exception>
        /// <exception cref="CryptographicException">
        /// If key unwrapping fails due to integrity check failure, or the KEK does not have the length of an AES key
        /// </exception>
        public static byte[] Unwrap(byte[] kek, byte[] wrappedKey)
        {
            if (kek == null) throw new ArgumentNullException(nameof(kek));
            if (wrappedKey == null) throw new ArgumentNullException(nameof(wrappedKey));
            if (wrappedKey.Length < BlockLength || wrappedKey.Length % SemiblockLength != 0)
            {
                throw new ArgumentException("Wrapped key must be at least 16 bytes and a multiple of 8 bytes", nameof(wrappedKey));
            }

            using Aes aes = CreateAes(kek);
            byte[] work = (byte[])wrappedKey.Clone();
            Span<byte> block = stackalloc byte[BlockLength];
            Span<byte> iv = stackalloc byte[SemiblockLength];
            BinaryPrimitives.WriteUInt64BigEndian(iv, DefaultIv);
            try
            {
                int n = (wrappedKey.Length / SemiblockLength) - 1;
                if (n == 1)
                {
                    aes.DecryptEcb(work, work, PaddingMode.None);
                }
                else
                {
                    UnwrapRounds(aes, work, n, block);
                }

                if (!Zeroing.FixedTimeEquals(work.AsSpan(0, SemiblockLength), iv))
                {
                    throw new CryptographicException("Key unwrap integrity check failed");
                }

                return work.AsSpan(SemiblockLength).ToArray();
            }
            finally
            {
                Zeroing.ZeroMemory(work);
                Zeroing.ZeroMemory(block);
            }
        }

        // RFC 3394, 2.2.2, index based: the first semiblock of work is A, the others are R[1] to R[n].
        private static void UnwrapRounds(Aes aes, byte[] work, int n, Span<byte> block)
        {
            for (int j = Rounds - 1; j >= 0; j--)
            {
                for (int i = n; i >= 1; i--)
                {
                    Span<byte> r = work.AsSpan(i * SemiblockLength, SemiblockLength);
                    ulong a = BinaryPrimitives.ReadUInt64BigEndian(work) ^ (ulong)((n * j) + i);
                    BinaryPrimitives.WriteUInt64BigEndian(block, a);
                    r.CopyTo(block[SemiblockLength..]);
                    aes.DecryptEcb(block, block, PaddingMode.None);
                    block[..SemiblockLength].CopyTo(work);
                    block[SemiblockLength..].CopyTo(r);
                }
            }
        }

        // The caller disposes the object, which clears its copy of the key.
        private static Aes CreateAes(byte[] kek)
        {
            Aes aes = Aes.Create();
            try
            {
                aes.Key = kek;
                return aes;
            }
            catch (ArgumentException ex)
            {
                aes.Dispose();
                throw new CryptographicException("The key encryption key does not have the length of an AES key.", ex);
            }
        }
    }
}
