// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the FileContentCryptor interface for v3 format.
    /// </summary>
    public sealed class FileContentCryptorImpl : IFileContentCryptor
    {
        private readonly RandomNumberGenerator _random;
        private readonly RevolvingMasterkey _revolvingMasterkey;

        /// <summary>
        /// Creates a new file content cryptor.
        /// </summary>
        /// <param name="revolvingMasterkey">The revolving masterkey</param>
        /// <param name="random">The random number generator</param>
        public FileContentCryptorImpl(RevolvingMasterkey revolvingMasterkey, RandomNumberGenerator random)
        {
            _revolvingMasterkey = revolvingMasterkey ?? throw new ArgumentNullException(nameof(revolvingMasterkey));
            _random = random ?? throw new ArgumentNullException(nameof(random));
        }

        /// <summary>
        /// Determines whether authentication can be skipped for performance reasons.
        /// </summary>
        /// <returns>Always false for GCM mode</returns>
        public bool CanSkipAuthentication()
        {
            return false; // Authentication is integral part of GCM
        }

        /// <summary>
        /// Gets the size in bytes of a cleartext chunk.
        /// </summary>
        /// <returns>The cleartext chunk size</returns>
        public int CleartextChunkSize()
        {
            return Constants.PAYLOAD_SIZE;
        }

        /// <summary>
        /// Gets the size in bytes of a ciphertext chunk.
        /// </summary>
        /// <returns>The ciphertext chunk size</returns>
        public int CiphertextChunkSize()
        {
            return Constants.CHUNK_SIZE;
        }

        /// <summary>
        /// Calculates the cleartext size of a whole encrypted file.
        /// </summary>
        /// <param name="ciphertextSize">The file size in bytes, including the header</param>
        /// <returns>The exact cleartext size in bytes</returns>
        /// <exception cref="InvalidCiphertextException">No complete file has this size</exception>
        public long CleartextSize(long ciphertextSize) => BlockLayout.Uvf.CleartextLength(ciphertextSize);

        /// <summary>
        /// Calculates the size of the whole encrypted file, including the header and the EOF block.
        /// </summary>
        /// <param name="cleartextSize">The cleartext size in bytes</param>
        /// <returns>The file size in bytes</returns>
        public long CiphertextSize(long cleartextSize) => BlockLayout.Uvf.CiphertextLength(cleartextSize);

        /// <summary>
        /// Gets the header size in bytes.
        /// </summary>
        /// <returns>The header size in bytes</returns>
        public int HeaderSize()
        {
            return FileHeaderImpl.SIZE;
        }

        /// <summary>
        /// Encrypts a chunk of data.
        /// </summary>
        /// <param name="cleartextChunk">The chunk to encrypt</param>
        /// <param name="chunkNumber">The number of the chunk in the stream</param>
        /// <param name="header">The file header</param>
        /// <returns>The encrypted chunk</returns>
        public Memory<byte> EncryptChunk(ReadOnlyMemory<byte> cleartextChunk, long chunkNumber, FileHeader header)
        {
            // Calculate actual required ciphertext size
            int actualCiphertextLength = Constants.GCM_NONCE_SIZE + cleartextChunk.Length + Constants.GCM_TAG_SIZE;
            var ciphertextBuffer = new Memory<byte>(new byte[actualCiphertextLength]); // Allocate only what's needed

            // Call the internal encrypt method that populates this buffer
            // This specific call path is for dir.uvf or similar one-off encryptions not going through EncryptingStream.
            EncryptChunk(cleartextChunk, ciphertextBuffer, chunkNumber, header); 
            
            return ciphertextBuffer; // Return the correctly sized buffer
        }

        /// <summary>
        /// Encrypts a chunk of data.
        /// </summary>
        /// <param name="cleartextChunk">The chunk to encrypt</param>
        /// <param name="ciphertextChunk">The buffer to store the encrypted chunk</param>
        /// <param name="chunkNumber">The number of the chunk in the stream</param>
        /// <param name="header">The file header</param>
        public void EncryptChunk(ReadOnlyMemory<byte> cleartextChunk, Memory<byte> ciphertextChunk, long chunkNumber, FileHeader header)
        {
            ValidateEncryptionParameters(cleartextChunk, ciphertextChunk, header);

            FileHeaderImpl headerImpl = FileHeaderImpl.Cast(header);

            // Generate nonce (IV)
            byte[] nonce = new byte[Constants.GCM_NONCE_SIZE];
            _random.GetBytes(nonce);

            // Debug: Log nonce values

            // Copy nonce to beginning of ciphertext
            nonce.CopyTo(ciphertextChunk);

            // Prepare AAD: chunk number + header nonce
            byte[] aad = CreateAad(chunkNumber, headerImpl);

            // Debug: Log AAD

            try
            {
                // Get content key, create a copy for independent use
                var contentKeyBytes = headerImpl.GetContentKey().GetEncoded();
                using var contentKey = new DestroyableSecretKey(contentKeyBytes, headerImpl.GetContentKey().Algorithm);

                // Encrypt using AES-GCM
                using var aesGcm = new AesGcm(contentKey.GetEncoded());

                // Encrypt in-place
                byte[] tag = new byte[Constants.GCM_TAG_SIZE];
                aesGcm.Encrypt(
                    nonce,
                    cleartextChunk.Span,
                    ciphertextChunk.Slice(Constants.GCM_NONCE_SIZE, cleartextChunk.Length).Span,
                    tag,
                    aad);

                // Copy tag to output
                tag.CopyTo(ciphertextChunk.Slice(Constants.GCM_NONCE_SIZE + cleartextChunk.Length, Constants.GCM_TAG_SIZE));
            }
            catch (CryptographicException ex)
            {
                Debug.WriteLine($"Encryption failed for chunk {chunkNumber}: {ex.Message}");
                throw new CryptoException("Encryption failed", ex);
            }
            finally
            {
                // Clear sensitive material
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(nonce);
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(aad);
            }
        }

        /// <summary>
        /// Decrypts a chunk of data.
        /// </summary>
        /// <param name="ciphertextChunk">The encrypted chunk</param>
        /// <param name="chunkNumber">The number of the chunk in the stream</param>
        /// <param name="header">The file header</param>
        /// <param name="authenticate">Whether to authenticate the chunk (must be true for GCM)</param>
        /// <returns>The decrypted chunk</returns>
        /// <exception cref="AuthenticationFailedException">If authentication fails</exception>
        public Memory<byte> DecryptChunk(ReadOnlyMemory<byte> ciphertextChunk, long chunkNumber, FileHeader header, bool authenticate)
        {
            // ValidateDecryptionParameters(ciphertextChunk, Memory<byte>.Empty, header, authenticate);
            // The ValidateDecryptionParameters has a check for cleartextChunk.IsEmpty which is not applicable here
            // as we are creating the buffer. We'll rely on inline checks or a more specific validation.

            if (header == null) throw new ArgumentNullException(nameof(header));
            if (!authenticate) throw new UnsupportedOperationException("Authentication cannot be disabled for GCM mode");
            if (ciphertextChunk.Length < Constants.GCM_NONCE_SIZE + Constants.GCM_TAG_SIZE) throw new ArgumentException($"Ciphertext chunk must be at least {Constants.GCM_NONCE_SIZE + Constants.GCM_TAG_SIZE} bytes to contain nonce and tag.", nameof(ciphertextChunk));
            // Unlike stream processing, for a single dir.uvf chunk, ciphertextChunk.Length should be exactly nonce+payload+tag.
            // However, the existing method doesn't enforce this, so we keep it flexible for now.
            // if (ciphertextChunk.Length > Constants.CHUNK_SIZE) throw new ArgumentException($"Ciphertext chunk must not exceed {Constants.CHUNK_SIZE} bytes", nameof(ciphertextChunk));


            int actualPayloadSize = ciphertextChunk.Length - Constants.GCM_NONCE_SIZE - Constants.GCM_TAG_SIZE;
            if (actualPayloadSize < 0) 
            {
                throw new ArgumentException("Ciphertext chunk is too small to contain valid payload after accounting for nonce and tag.", nameof(ciphertextChunk));
            }
            
            // Allocate buffer for plaintext - precisely the payload size
            var cleartextBuffer = new Memory<byte>(new byte[actualPayloadSize]);

            // Decrypt (this calls the internal void DecryptChunk)
            // The void DecryptChunk will internally check if cleartextBuffer is large enough for its derived payloadSize.
            int bytesDecrypted = DecryptChunk(ciphertextChunk, cleartextBuffer, chunkNumber, header, authenticate);

            // Ensure the returned slice matches the actual number of bytes decrypted,
            // which should be equal to actualPayloadSize.
            return cleartextBuffer.Slice(0, bytesDecrypted); 
        }

        /// <summary>
        /// Decrypts a chunk of data.
        /// </summary>
        /// <param name="ciphertextChunk">The encrypted chunk data</param>
        /// <param name="cleartextChunk">The buffer to store the decrypted chunk</param>
        /// <param name="chunkNumber">The chunk number</param>
        /// <param name="header">The file header</param>
        /// <param name="authenticate">Whether to authenticate the data</param>
        /// <exception cref="ArgumentException">If the ciphertext chunk is too small</exception>
        /// <exception cref="AuthenticationFailedException">If the data fails authentication</exception>
        public int DecryptChunk(ReadOnlyMemory<byte> ciphertextChunk, Memory<byte> cleartextChunk, long chunkNumber, FileHeader header, bool authenticate)
        {
            ValidateDecryptionParameters(ciphertextChunk, cleartextChunk, header, authenticate);

            FileHeaderImpl headerImpl = FileHeaderImpl.Cast(header);

            // Extract nonce from beginning of ciphertext
            byte[] nonce = new byte[Constants.GCM_NONCE_SIZE];
            ciphertextChunk.Slice(0, Constants.GCM_NONCE_SIZE).CopyTo(nonce);

            // Calculate payload size (total - nonce - tag)
            int payloadSize = ciphertextChunk.Length - Constants.GCM_NONCE_SIZE - Constants.GCM_TAG_SIZE;
            if (payloadSize < 0)
            {
                throw new ArgumentException("Ciphertext chunk is too small to contain nonce and tag.", nameof(ciphertextChunk));
            }

            // Check if the provided cleartext buffer is large enough
            if (cleartextChunk.Length < payloadSize)
            {
                throw new ArgumentException("Provided cleartext buffer is too small for the decrypted payload.", nameof(cleartextChunk));
            }

            // Extract tag from the end of ciphertext
            byte[] tag = new byte[Constants.GCM_TAG_SIZE];
            ciphertextChunk.Slice(ciphertextChunk.Length - Constants.GCM_TAG_SIZE, Constants.GCM_TAG_SIZE).CopyTo(tag);

            // Prepare AAD if authentication is enabled
            byte[] aad = Array.Empty<byte>();
            if (authenticate && !CanSkipAuthentication())
            {
                aad = CreateAad(chunkNumber, headerImpl);
            }
            else if (authenticate)
            {
                // Should not happen with GCM, as CanSkipAuthentication is false
                throw new InvalidOperationException("Authentication required but skipping is not supported.");
            }

            try
            {
                // Get content key from header
                var contentKeyBytes = headerImpl.GetContentKey().GetEncoded();
                using var contentKey = new DestroyableSecretKey(contentKeyBytes, headerImpl.GetContentKey().Algorithm);

                // Decrypt using AES-GCM
                using var aesGcm = new AesGcm(contentKey.GetEncoded());

                aesGcm.Decrypt(
                    nonce,
                    ciphertextChunk.Slice(Constants.GCM_NONCE_SIZE, payloadSize).Span, // Ciphertext payload
                    tag,
                    cleartextChunk.Slice(0, payloadSize).Span, // Destination for plaintext
                    aad);

                // Return the actual number of bytes decrypted
                return payloadSize;
            }
            catch (CryptographicException ex)
            {
                // Authentication likely failed
                Debug.WriteLine($"Decryption failed for chunk {chunkNumber}: {ex.Message}");
                throw new AuthenticationFailedException("Chunk decryption failed, possibly due to invalid authentication tag.", ex);
            }
            finally
            {
                // Clean up sensitive data
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(nonce);
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(aad);
                UvfLib.Core.Common.CryptographicOperations.ZeroMemory(tag);
            }
        }

        /// <summary>The block's associated data: bigEndian(uint32 block number) | headerNonce.</summary>
        private static byte[] CreateAad(long chunkNumber, FileHeaderImpl header)
        {
            if (chunkNumber is < 0 or > uint.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(chunkNumber), "A UVF block number is an unsigned 32-bit integer.");
            }

            byte[] blockNumber = new byte[UvfSpec.BlockNumberLength];
            BinaryPrimitives.WriteUInt32BigEndian(blockNumber, (uint)chunkNumber);
            return ByteBuffers.Concat(blockNumber, header.GetNonce());
        }

        private static void ValidateEncryptionParameters(ReadOnlyMemory<byte> cleartextChunk, Memory<byte> ciphertextChunk, FileHeader header)
        {
            if (header == null)
            {
                throw new ArgumentNullException(nameof(header));
            }

            if (cleartextChunk.Length > Constants.PAYLOAD_SIZE)
            {
                throw new ArgumentException($"Cleartext chunk size exceeds maximum of {Constants.PAYLOAD_SIZE} bytes", nameof(cleartextChunk));
            }

            int requiredCiphertextLength = Constants.GCM_NONCE_SIZE + cleartextChunk.Length + Constants.GCM_TAG_SIZE;
            if (ciphertextChunk.Length < requiredCiphertextLength)
            {
                throw new ArgumentException($"Ciphertext chunk buffer must be at least {requiredCiphertextLength} bytes to hold nonce, data, and tag.", nameof(ciphertextChunk));
            }
        }

        private static void ValidateDecryptionParameters(ReadOnlyMemory<byte> ciphertextChunk, Memory<byte> cleartextChunk, FileHeader header, bool authenticate)
        {
            if (header == null)
            {
                throw new ArgumentNullException(nameof(header));
            }

            // For GCM, authentication is mandatory
            if (!authenticate)
            {
                throw new UnsupportedOperationException("Authentication cannot be disabled for GCM mode");
            }

            // Minimal size check
            if (ciphertextChunk.Length < Constants.GCM_NONCE_SIZE + Constants.GCM_TAG_SIZE)
            {
                throw new ArgumentException($"Ciphertext chunk must be at least {Constants.GCM_NONCE_SIZE + Constants.GCM_TAG_SIZE} bytes", nameof(ciphertextChunk));
            }

            // Maximum size check
            if (ciphertextChunk.Length > Constants.CHUNK_SIZE)
            {
                throw new ArgumentException($"Ciphertext chunk must not exceed {Constants.CHUNK_SIZE} bytes", nameof(ciphertextChunk));
            }

            // Skip cleartext buffer check if buffer is empty (case when we're returning a new buffer)
            if (!cleartextChunk.IsEmpty)
            {
                // Calculate payload size (total - nonce - tag)
                int payloadSize = ciphertextChunk.Length - Constants.GCM_NONCE_SIZE - Constants.GCM_TAG_SIZE;

                // Ensure cleartext buffer is large enough
                if (cleartextChunk.Length < payloadSize)
                {
                    throw new ArgumentException($"Cleartext chunk buffer must be at least {payloadSize} bytes", nameof(cleartextChunk));
                }
            }
        }
    }

    /// <summary>
    /// Exception thrown when an operation is not supported.
    /// </summary>
    public class UnsupportedOperationException : Exception
    {
        /// <summary>
        /// Creates a new UnsupportedOperationException.
        /// </summary>
        public UnsupportedOperationException() : base() { }

        /// <summary>
        /// Creates a new UnsupportedOperationException with the specified message.
        /// </summary>
        /// <param name="message">The exception message</param>
        public UnsupportedOperationException(string message) : base(message) { }

        /// <summary>
        /// Creates a new UnsupportedOperationException with the specified message and inner exception.
        /// </summary>
        /// <param name="message">The exception message</param>
        /// <param name="innerException">The inner exception</param>
        public UnsupportedOperationException(string message, Exception innerException) : base(message, innerException) { }
    }
}
