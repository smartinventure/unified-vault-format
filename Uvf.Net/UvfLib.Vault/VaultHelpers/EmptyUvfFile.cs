using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>The smallest valid UVF file: a header and the EOF block.</summary>
    internal static class EmptyUvfFile
    {
        public const int Size = BlockLayout.FileHeaderSize + BlockLayout.BlockOverhead;

        /// <summary>Writes the file with a single write, so that no other handle finds half of it, and flushes it.</summary>
        public static void Write(Stream output, Memory<byte> encryptedHeader, ChunkCipher cipher)
        {
            byte[] file = new byte[Size];
            encryptedHeader.Span.CopyTo(file);
            cipher.Encrypt(ReadOnlySpan<byte>.Empty, file.AsSpan(BlockLayout.FileHeaderSize), 0);
            output.Position = 0;
            output.Write(file, 0, file.Length);
            output.Flush();
        }
    }
}
