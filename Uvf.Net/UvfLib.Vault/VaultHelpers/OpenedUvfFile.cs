using UvfLib.Core.Api;

namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>A UVF file whose header and last block are authentic, so it is complete.</summary>
    /// <param name="Header">The decrypted header. The receiver disposes it.</param>
    /// <param name="CleartextLength">The cleartext length of the file.</param>
    internal readonly record struct OpenedUvfFile(FileHeader Header, long CleartextLength);
}
