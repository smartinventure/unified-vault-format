using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Reads the dir.c9r of a Cryptomator directory, the one rule for every caller: what is listed, entered, found, moved
    /// or deleted is the same directory. The size limits are those of cryptofs (DirectoryIdLoader): an empty dir.c9r or one
    /// larger than 1000 bytes is damaged. Unlike cryptofs, which takes the bytes as they are, white space around the ID is
    /// trimmed, as this library always did, so a dir.c9r of only white space is damaged too; and the ID is taken as ASCII,
    /// so characters outside ASCII would lead to another content directory than in cryptofs. Cryptomator writes a bare
    /// UUID, which both read alike.
    /// </summary>
    internal static class CryptomatorDirectoryFile
    {
        /// <summary>As in cryptofs (DirectoryIdLoader, MAX_DIR_ID_LENGTH): a larger dir.c9r is damaged.</summary>
        public const long MaxSize = 1000;

        /// <summary>
        /// The directory that a dir.c9r, or a retired one, points to; null if the file is missing or damaged: empty, larger
        /// than <see cref="MaxSize"/>, or only white space.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public static async Task<DirectoryMetadata?> TryReadAsync(IStorage storage, VaultHandler vault, string file, CancellationToken cancellationToken)
        {
            FileObject? info = await storage.TryGetFileInfoAsync(file, cancellationToken).ConfigureAwait(false);
            if (info is not { IsDirectory: false } || info.Size <= 0 || info.Size > MaxSize)
            {
                return null;
            }

            byte[] content = await StorageFileContent.ReadAsync(storage, file, info.Size, cancellationToken).ConfigureAwait(false);
            string id = Encoding.UTF8.GetString(content).Trim();
            return id.Length == 0 ? null : vault.CreateCryptomatorV8DirectoryMetadataFromUuid(id);
        }
    }
}
