using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.V3;

namespace UvfLib.Core.Uvf;

/// <summary>
/// Encrypts and decrypts dir.uvf and symlink.uvf in memory. They have the header and the body of any file;
/// only the header key differs.
/// </summary>
public static class UvfSmallFile
{
    /// <summary>Encrypts <paramref name="cleartext"/> with a new header.</summary>
    /// <param name="nodeType">Selects the header key.</param>
    /// <param name="cryptor">The cryptor of the vault.</param>
    /// <param name="cleartext">The content.</param>
    /// <param name="seedId">The seed for the header key; the latest one if null.</param>
    /// <returns>The complete file.</returns>
    public static byte[] Encrypt(UvfNodeType nodeType, CryptorImpl cryptor, ReadOnlyMemory<byte> cleartext, int? seedId = null)
    {
        ArgumentNullException.ThrowIfNull(cryptor);

        BlockLayout layout = BlockLayout.Uvf;
        IFileContentCryptor contentCryptor = cryptor.FileContentCryptor();
        FileHeaderCryptor headerCryptor = cryptor.FileHeaderCryptor(nodeType, seedId);
        byte[] file = new byte[layout.CiphertextLength(cleartext.Length)];

        using FileHeader header = headerCryptor.Create();
        headerCryptor.EncryptHeader(header).CopyTo(file);

        Memory<byte> body = file.AsMemory(BlockLayout.FileHeaderSize);
        for (long number = 0; !body.IsEmpty; number++)
        {
            int size = Math.Min(cleartext.Length, layout.CleartextSize);
            contentCryptor.EncryptChunk(cleartext[..size], body, number, header);
            cleartext = cleartext[size..];
            body = body[(size + BlockLayout.BlockOverhead)..];
        }

        return file;
    }

    /// <summary>Decrypts a complete file.</summary>
    /// <param name="nodeType">The type the file is expected to have.</param>
    /// <param name="cryptor">The cryptor of the vault.</param>
    /// <param name="file">The complete file.</param>
    /// <param name="seedId">The seed the file's header refers to.</param>
    /// <returns>The content.</returns>
    /// <exception cref="InvalidCiphertextException">The file is truncated, or its spec version or seed is unknown.</exception>
    /// <exception cref="AuthenticationFailedException">The file is damaged or belongs to another node type.</exception>
    /// <exception cref="ArgumentException">The file does not start like a UVF file.</exception>
    public static byte[] Decrypt(UvfNodeType nodeType, CryptorImpl cryptor, ReadOnlyMemory<byte> file, out int seedId)
    {
        ArgumentNullException.ThrowIfNull(cryptor);

        byte[] cleartext = new byte[BlockLayout.Uvf.CleartextLength(file.Length)];
        try
        {
            using FileHeaderImpl header = FileHeaderImpl.Cast(
                cryptor.FileHeaderCryptor(nodeType).DecryptHeader(file[..BlockLayout.FileHeaderSize]));
            DecryptBody(cryptor.FileContentCryptor(), header, file[BlockLayout.FileHeaderSize..], cleartext);
            seedId = header.GetSeedId();
            return cleartext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(cleartext); // of the blocks before the damaged one
            throw;
        }
    }

    private static void DecryptBody(IFileContentCryptor cryptor, FileHeader header, ReadOnlyMemory<byte> body, Memory<byte> cleartext)
    {
        for (long number = 0; !body.IsEmpty; number++)
        {
            int size = Math.Min(body.Length, BlockLayout.Uvf.CiphertextSize);
            cleartext = cleartext[cryptor.DecryptChunk(body[..size], cleartext, number, header, true)..];
            body = body[size..];
        }
    }
}
