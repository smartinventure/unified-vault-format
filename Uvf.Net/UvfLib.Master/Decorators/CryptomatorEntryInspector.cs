using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.CryptomatorV8;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>Looks at the folders and content directories of a Cryptomator v8 vault, without changing anything.</summary>
    /// <param name="storage">The storage below the vault.</param>
    /// <param name="vault">The keys.</param>
    /// <param name="vaultBasePath">The folder of the vault in the storage.</param>
    internal sealed class CryptomatorEntryInspector(IStorage storage, VaultHandler vault, string vaultBasePath)
    {
        /// <summary>The largest dir.c9r, name.c9s or dirid.c9r that is read.</summary>
        private const long MaxSize = 4096;

        public string ContentPathOf(DirectoryMetadata metadata)
            => PathNormalizer.CombineWithMountPoint(vaultBasePath, PathNormalizer.NormalizeVaultDirectoryPath(vault.GetDirectoryPath(metadata)));

        /// <summary>
        /// Whether a folder in a content directory has a name that the directory's listing accepts: its encrypted name, or
        /// for a shortened one the name in its name.c9s, decrypts with the ID of that directory. Only then can it be an
        /// entry there. A copy that a sync service made (<c>name (1).c9r</c>) is not accepted.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> IsAcceptedAsync(DirectoryMetadata directory, string folder, CancellationToken cancellationToken)
        {
            string name = Path.GetFileName(folder);
            if (name.EndsWith(CryptomatorFolderFiles.EncryptedSuffix, StringComparison.Ordinal))
            {
                return Decrypts(name, directory);
            }

            if (!name.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal))
            {
                return false;
            }

            byte[]? longName = await TryReadSmallFileAsync(Path.Combine(folder, CryptomatorFolderFiles.InflatedName), cancellationToken).ConfigureAwait(false);
            string? text = longName is null ? null : Encoding.UTF8.GetString(longName).Trim();
            return text is not null && NameShorteningHelper.ValidateShortenedName(name, text) && Decrypts(text, directory);
        }

        /// <summary>What a folder holds: a directory, what an interrupted change left, or something else.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<CryptomatorEntry> LookIntoFolderAsync(string folder, CancellationToken cancellationToken)
        {
            FileObject[] items = (await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray();
            string[] names = items.Where(item => !item.IsDirectory).Select(CryptomatorFolderFiles.NameOf).ToArray();
            if (!names.Contains(CryptomatorFolderFiles.Directory))
            {
                bool isLeftover = names.Any(CryptomatorFolderFiles.IsRetired)
                    || (names.All(CryptomatorFolderFiles.IsOwn) && !items.Any(item => item.IsDirectory));
                return new CryptomatorEntry(folder, isLeftover ? CryptomatorEntryKind.Leftover : CryptomatorEntryKind.Other, null, names);
            }

            DirectoryMetadata? metadata = await TryReadDirectoryIdAsync(Path.Combine(folder, CryptomatorFolderFiles.Directory), cancellationToken).ConfigureAwait(false);
            return new CryptomatorEntry(folder, metadata is null ? CryptomatorEntryKind.Other : CryptomatorEntryKind.Directory, metadata, names);
        }

        /// <summary>The directory that a dir.c9r, or a retired one, points to; null if the file is missing or damaged.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<DirectoryMetadata?> TryReadDirectoryIdAsync(string file, CancellationToken cancellationToken)
        {
            byte[]? content = await TryReadSmallFileAsync(file, cancellationToken).ConfigureAwait(false);
            string id = content is null ? string.Empty : Encoding.UTF8.GetString(content).Trim();
            return id.Length == 0 ? null : vault.CreateCryptomatorV8DirectoryMetadataFromUuid(id);
        }

        /// <summary>
        /// Whether the dirid.c9r in a content directory names another directory: then the content directory is not the one
        /// of this directory, e.g. because a link leads there. A missing or damaged one tells nothing.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> BelongsToAnotherAsync(string content, DirectoryMetadata directory, CancellationToken cancellationToken)
        {
            byte[]? encrypted = await TryReadSmallFileAsync(Path.Combine(content, CryptomatorFolderFiles.DirectoryIdBackup), cancellationToken).ConfigureAwait(false);
            if (encrypted is null)
            {
                return false;
            }

            byte[] id;
            try
            {
                using var decrypting = vault.GetDecryptingStream(new MemoryStream(encrypted));
                using var cleartext = new MemoryStream();
                await decrypting.CopyToAsync(cleartext, cancellationToken).ConfigureAwait(false);
                id = cleartext.ToArray();
            }
            catch (Exception ex) when (ex is CryptoException or InvalidDataException or EndOfStreamException or IOException)
            {
                return false; // damaged
            }

            return !id.AsSpan().SequenceEqual(DirectoryMetadataImpl.Cast(directory).DirIdBytes());
        }

        /// <summary>Whether a folder exists and holds nothing but the directory ID backup.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> HoldsOnlyIdBackupAsync(string content, CancellationToken cancellationToken)
            => (await storage.ReadDirAsync(content, readOnly: true, cancellationToken).ConfigureAwait(false))
                .All(item => !item.IsDirectory && CryptomatorFolderFiles.NameOf(item) == CryptomatorFolderFiles.DirectoryIdBackup);

        /// <summary>
        /// The cleartext of an encrypted name in a directory; null if it does not decrypt, as the name of a copy that a sync
        /// service made (<c>name (1).c9r</c>, <c>dirid (1).c9r</c>).
        /// </summary>
        public string? TryDecryptName(string encryptedName, DirectoryMetadata directory)
        {
            try
            {
                return vault.DecryptFilename(encryptedName, directory);
            }
            catch (Exception ex) when (ex is CryptoException or ArgumentException)
            {
                return null;
            }
        }

        private bool Decrypts(string encryptedName, DirectoryMetadata directory) => TryDecryptName(encryptedName, directory) is not null;

        private async Task<byte[]?> TryReadSmallFileAsync(string file, CancellationToken cancellationToken)
        {
            FileObject? info = await storage.TryGetFileInfoAsync(file, cancellationToken).ConfigureAwait(false);
            return info is { IsDirectory: false } && info.Size > 0 && info.Size <= MaxSize
                ? await StorageFileContent.ReadAsync(storage, file, info.Size, cancellationToken).ConfigureAwait(false)
                : null;
        }
    }
}
