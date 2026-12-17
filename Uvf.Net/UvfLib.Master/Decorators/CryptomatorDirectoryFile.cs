using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Reads the dir.c9r of a Cryptomator directory, the one rule for every caller: what is listed, entered, found, moved
    /// or deleted is the same directory.
    /// </summary>
    internal static class CryptomatorDirectoryFile
    {
        /// <summary>As in cryptofs (DirectoryIdLoader): a larger dir.c9r is damaged.</summary>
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
