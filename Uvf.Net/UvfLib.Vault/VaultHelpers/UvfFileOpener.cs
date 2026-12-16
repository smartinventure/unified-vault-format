using System.Buffers;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// Opens an existing UVF file for reading or writing: checks that its size is possible and that its last block is
    /// authentic at that position, so no block was cut off. Another handle may be changing the file right now, so an
    /// invalid file is looked at again, from its header on, for as long as <see cref="FileChangeWatch"/> allows.
    /// </summary>
    internal sealed class UvfFileOpener
    {
        private static readonly BlockLayout s_layout = BlockLayout.Uvf;

        private readonly Cryptor _cryptor;
        private readonly Stream _file;
        private readonly FileChangeTiming _timing;
        private readonly FileHeader? _knownHeader;

        // What the last look saw: header and last block.
        private readonly byte[] _seen = new byte[BlockLayout.FileHeaderSize + s_layout.CiphertextSize];
        private int _seenLength;
        private long _fileLength;

        private UvfFileOpener(Cryptor cryptor, Stream file, FileChangeTiming timing, FileHeader? knownHeader)
        {
            _cryptor = cryptor;
            _file = file;
            _timing = timing;
            _knownHeader = knownHeader;
        }

        /// <summary>Opens the file and leaves the cleartext of its last block in <paramref name="lastBlock"/>.</summary>
        /// <exception cref="CryptoException">The file is truncated or damaged.</exception>
        public static OpenedUvfFile Open(Cryptor cryptor, Stream file, FileChangeTiming timing, byte[] lastBlock) =>
            new UvfFileOpener(cryptor, file, timing, null).Open(lastBlock);

        /// <summary>
        /// Opens the file. If <paramref name="knownHeader"/> is given, it is used instead of the one in the file; it is
        /// disposed if the file is rejected.
        /// </summary>
        /// <exception cref="CryptoException">The file is truncated or damaged.</exception>
        public static OpenedUvfFile Open(Cryptor cryptor, Stream file, FileChangeTiming timing, FileHeader? knownHeader = null)
        {
            byte[] lastBlock = ArrayPool<byte>.Shared.Rent(s_layout.CleartextSize);
            try
            {
                return new UvfFileOpener(cryptor, file, timing, knownHeader).Open(lastBlock);
            }
            catch
            {
                knownHeader?.Dispose();
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(lastBlock);
                ArrayPool<byte>.Shared.Return(lastBlock);
            }
        }

        /// <summary>Makes a stream see what others have changed in the file, before looking at it again.</summary>
        public static void Refresh(Stream file)
        {
            DropReadAhead(file);
            (file as IRefreshableStream)?.RefreshLength();
        }

        /// <summary>A <see cref="FileStream"/> may hold bytes it has read before another handle changed them.</summary>
        public static void DropReadAhead(Stream file)
        {
            if (file is FileStream)
            {
                file.Flush();
            }
        }

        private OpenedUvfFile Open(byte[] lastBlock)
        {
            var watch = new FileChangeWatch(_timing);
            DropReadAhead(_file);
            while (true)
            {
                try
                {
                    return Look(lastBlock);
                }
                // ArgumentException: the header does not start like one, e.g. because it is not written yet.
                catch (Exception ex) when (ex is CryptoException or ArgumentException)
                {
                    if (!watch.WaitForChange(_fileLength, _seen.AsSpan(0, _seenLength)))
                    {
                        throw;
                    }

                    Refresh(_file);
                }
            }
        }

        private OpenedUvfFile Look(byte[] lastBlock)
        {
            _seenLength = 0;
            _fileLength = _file.Length;

            if (See(0, BlockLayout.FileHeaderSize) < BlockLayout.FileHeaderSize)
            {
                throw new InvalidCiphertextException("Input stream ended before header could be fully read.");
            }

            FileHeader header = _knownHeader ?? _cryptor.FileHeaderCryptor().DecryptHeader(_seen.AsMemory(0, BlockLayout.FileHeaderSize));
            try
            {
                long length = s_layout.CleartextLength(_fileLength);
                AuthenticateLastBlock(header, length, lastBlock);
                return new OpenedUvfFile(header, length);
            }
            catch when (_knownHeader == null)
            {
                header.Dispose();
                throw;
            }
        }

        private void AuthenticateLastBlock(FileHeader header, long length, byte[] lastBlock)
        {
            (long number, long cleartextSize) = Math.DivRem(length, s_layout.CleartextSize);
            int size = (int)cleartextSize + BlockLayout.BlockOverhead;
            if (See(BlockLayout.FileHeaderSize + number * s_layout.CiphertextSize, size) < size)
            {
                throw new InvalidCiphertextException("The last block does not match the file size. The file is truncated or was changed while it was opened.");
            }

            using ChunkCipher cipher = ChunkCipher.For(header);
            try
            {
                cipher.Decrypt(_seen.AsSpan(BlockLayout.FileHeaderSize, size), lastBlock, number);
            }
            catch (CryptographicException ex)
            {
                throw new AuthenticationFailedException("The last block is not authentic. The file is truncated or damaged.", ex);
            }
        }

        /// <summary>Reads up to <paramref name="count"/> bytes behind what was seen so far.</summary>
        private int See(long position, int count)
        {
            _file.Position = position;
            int read = _file.ReadAtLeast(_seen.AsSpan(_seenLength, count), count, throwOnEndOfStream: false);
            _seenLength += read;
            return read;
        }
    }
}
