using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// The AES-GCM content cipher of one file, shared by UVF v3 and Cryptomator v8. Both lay a chunk out as
    /// nonce (12) | ciphertext | tag (16) and authenticate bigEndian(chunkNumber) | headerNonce; the chunk size and
    /// the width of the number come from the format's <see cref="BlockLayout"/>.
    /// One instance keeps one <see cref="AesGcm"/> for the file's content key, so a chunk costs a single
    /// encrypt or decrypt call instead of a fresh key schedule, two key copies and several small arrays.
    /// Not thread-safe: parallel workers each take their own instance from a <see cref="ChunkCipherPool"/>.
    /// </summary>
    internal sealed class ChunkCipher : IDisposable
    {
        public const int NonceSize = 12;
        public const int TagSize = 16;
        public const int Overhead = NonceSize + TagSize;
        private const int MaxAadSize = sizeof(long) + NonceSize;

        private readonly AesGcm _aes;
        private readonly byte[] _headerNonce;

        private ChunkCipher(byte[] contentKey, byte[] headerNonce, BlockLayout layout)
        {
            _aes = new AesGcm(contentKey, TagSize);
            _headerNonce = headerNonce;
            Layout = layout;
        }

        /// <summary>The block layout of the file's format.</summary>
        public BlockLayout Layout { get; }

        /// <summary>A cipher for the file whose decrypted header is <paramref name="header"/>.</summary>
        public static ChunkCipher For(FileHeader header)
        {
            var (key, nonce, layout) = header switch
            {
                UvfLib.Core.V3.FileHeaderImpl v3 => (v3.GetContentKey().GetEncoded(), v3.GetNonce(), BlockLayout.Uvf),
                UvfLib.Core.CryptomatorV8.FileHeaderImpl v8 =>
                    (v8.GetPayload().GetContentKey().GetEncoded(), v8.GetNonce(), BlockLayout.CryptomatorV8),
                _ => throw new NotSupportedException($"Unsupported FileHeader type: {header?.GetType()}"),
            };
            try
            {
                return new ChunkCipher(key, nonce, layout);
            }
            finally
            {
                // AesGcm keeps its own copy of the key schedule; this copy is no longer needed.
                CryptographicOperations.ZeroMemory(key);
            }
        }

        /// <summary>
        /// Encrypts <paramref name="cleartext"/> as chunk <paramref name="chunkNumber"/> into
        /// <paramref name="destination"/> (nonce | ciphertext | tag) with a fresh random nonce.
        /// Returns the bytes written: cleartext length + <see cref="Overhead"/>.
        /// </summary>
        public int Encrypt(ReadOnlySpan<byte> cleartext, Span<byte> destination, long chunkNumber)
        {
            Span<byte> nonce = stackalloc byte[NonceSize];
            RandomNumberGenerator.Fill(nonce); // a nonce is never reused: every write of a chunk draws a new one
            return Encrypt(cleartext, destination, chunkNumber, nonce);
        }

        /// <summary>
        /// Encrypts with a given nonce. Only for test vectors: using a nonce twice breaks AES-GCM.
        /// </summary>
        internal int Encrypt(ReadOnlySpan<byte> cleartext, Span<byte> destination, long chunkNumber, ReadOnlySpan<byte> nonce)
        {
            int length = cleartext.Length + Overhead;
            if (destination.Length < length)
                throw new ArgumentException("Destination too small for the encrypted chunk.", nameof(destination));

            Span<byte> aad = WriteAad(stackalloc byte[MaxAadSize], chunkNumber);
            nonce.CopyTo(destination);
            _aes.Encrypt(nonce, cleartext, destination.Slice(NonceSize, cleartext.Length),
                destination.Slice(NonceSize + cleartext.Length, TagSize), aad);
            return length;
        }

        /// <summary>
        /// Authenticates and decrypts chunk <paramref name="chunkNumber"/> into <paramref name="destination"/>.
        /// Returns the cleartext length. Throws <see cref="AuthenticationTagMismatchException"/> on a bad tag.
        /// </summary>
        public int Decrypt(ReadOnlySpan<byte> chunk, Span<byte> destination, long chunkNumber)
        {
            int length = chunk.Length - Overhead;
            if (length < 0)
                throw new InvalidCiphertextException($"Chunk {chunkNumber} is shorter than its nonce and tag.");
            if (destination.Length < length)
                throw new ArgumentException("Destination too small for the decrypted chunk.", nameof(destination));

            Span<byte> aad = WriteAad(stackalloc byte[MaxAadSize], chunkNumber);
            _aes.Decrypt(chunk.Slice(0, NonceSize), chunk.Slice(NonceSize, length),
                chunk.Slice(NonceSize + length, TagSize), destination.Slice(0, length), aad);
            return length;
        }

        /// <summary>Fills <paramref name="buffer"/> and returns the part of it that the format uses.</summary>
        private Span<byte> WriteAad(Span<byte> buffer, long chunkNumber)
        {
            int numberSize = Layout.BlockNumberBytes;
            if (numberSize == sizeof(uint))
            {
                if (chunkNumber is < 0 or > uint.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(chunkNumber), "A UVF block number is an unsigned 32-bit integer.");
                BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)chunkNumber);
            }
            else
            {
                BinaryPrimitives.WriteInt64BigEndian(buffer, chunkNumber);
            }

            _headerNonce.CopyTo(buffer.Slice(numberSize));
            return buffer.Slice(0, numberSize + NonceSize);
        }

        public void Dispose() => _aes.Dispose();
    }

    /// <summary>
    /// Ciphers for one file, handed out one per worker so chunks can be encrypted or decrypted in parallel.
    /// Instances are created on demand from the header and reused until the pool is disposed.
    /// </summary>
    internal sealed class ChunkCipherPool : IDisposable
    {
        private readonly FileHeader _header;
        private readonly ConcurrentBag<ChunkCipher> _idle = new();
        private readonly ConcurrentBag<ChunkCipher> _all = new();

        public ChunkCipherPool(FileHeader header)
        {
            _header = header ?? throw new ArgumentNullException(nameof(header));
        }

        public ChunkCipher Rent()
        {
            if (_idle.TryTake(out var cipher)) return cipher;
            cipher = ChunkCipher.For(_header);
            _all.Add(cipher);
            return cipher;
        }

        public void Return(ChunkCipher cipher) => _idle.Add(cipher);

        public void Dispose()
        {
            foreach (var cipher in _all) cipher.Dispose();
            _all.Clear();
            _idle.Clear();
        }
    }
}
