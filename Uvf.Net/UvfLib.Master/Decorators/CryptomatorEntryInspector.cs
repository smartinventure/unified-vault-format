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
        /// <summary>The largest dirid.c9r that is read. See <see cref="CryptomatorDirectoryFile"/> for dir.c9r.</summary>
        private const long MaxIdBackupSize = 4096;

        public string ContentPathOf(DirectoryMetadata metadata)
            => StoragePaths.Combine(vaultBasePath, vault.GetDirectoryPath(metadata));

        /// <summary>
        /// Whether a folder in a content directory has a name that the directory's listing accepts: its encrypted name, or
        /// for a shortened one the name in its name.c9s, decrypts with the ID of that directory. Only then can it be an
        /// entry there. A copy that a sync service made (<c>name (1).c9r</c>) is not accepted.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> IsAcceptedAsync(DirectoryMetadata directory, string folder, CancellationToken cancellationToken)
            => await TryReadNameAsync(directory, folder, cancellationToken).ConfigureAwait(false) is not null;

        /// <summary>The name of an entry in a content directory; null if <see cref="IsAcceptedAsync"/> is false for it.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<string?> TryReadNameAsync(DirectoryMetadata directory, string entry, CancellationToken cancellationToken)
        {
            string name = Path.GetFileName(entry);
            if (name.EndsWith(CryptomatorFolderFiles.EncryptedSuffix, StringComparison.Ordinal))
            {
                return TryDecryptName(name, directory);
            }

            if (!name.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal))
            {
                return null;
            }

            byte[]? longName = await TryReadSmallFileAsync(StoragePaths.Combine(entry, CryptomatorFolderFiles.InflatedName), CryptomatorFolderFiles.MaxInflatedNameSize, cancellationToken).ConfigureAwait(false);
            string? text = longName is null ? null : Encoding.UTF8.GetString(longName).Trim();
            return text is not null && NameShorteningHelper.ValidateShortenedName(name, text) ? TryDecryptName(text, directory) : null;
        }

        /// <summary>The directories whose folders are in a content directory. Damaged ones and copies are left out.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<List<DirectoryMetadata>> ReadDirectoriesAsync(string content, CancellationToken cancellationToken)
        {
            var found = new List<DirectoryMetadata>();
            IEnumerable<FileObject> items = await storage.ReadDirAsync(content, readOnly: true, cancellationToken).ConfigureAwait(false);
            foreach (FileObject folder in items.Where(item => item.IsDirectory).ToArray())
            {
                string file = StoragePaths.Combine(content, CryptomatorFolderFiles.NameOf(folder), CryptomatorFolderFiles.Directory);
                if (await TryReadDirectoryIdAsync(file, cancellationToken).ConfigureAwait(false) is { } directory)
                {
                    found.Add(directory);
                }
            }

            return found;
        }

        /// <summary>The directory of a content directory according to its dirid.c9r; null if that is missing, damaged or wrong.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<DirectoryMetadata?> TryReadIdBackupAsync(string content, CancellationToken cancellationToken)
        {
            byte[]? id = await TryDecryptIdBackupAsync(content, cancellationToken).ConfigureAwait(false);
            DirectoryMetadata? directory = id is { Length: > 0 } ? vault.CreateCryptomatorV8DirectoryMetadataFromUuid(Encoding.ASCII.GetString(id)) : null;
            return directory is not null && ContentPathOf(directory) == content ? directory : null;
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

            DirectoryMetadata? metadata = await TryReadDirectoryIdAsync(StoragePaths.Combine(folder, CryptomatorFolderFiles.Directory), cancellationToken).ConfigureAwait(false);
            return new CryptomatorEntry(folder, metadata is null ? CryptomatorEntryKind.Other : CryptomatorEntryKind.Directory, metadata, names);
        }

        /// <summary>The directory that a dir.c9r, or a retired one, points to; null if the file is missing or damaged.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public Task<DirectoryMetadata?> TryReadDirectoryIdAsync(string file, CancellationToken cancellationToken)
            => CryptomatorDirectoryFile.TryReadAsync(storage, vault, file, cancellationToken);

        /// <summary>
        /// Whether the dirid.c9r in a content directory names another directory: then the content directory is not the one
        /// of this directory, e.g. because a link leads there. A missing or damaged one tells nothing.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> BelongsToAnotherAsync(string content, DirectoryMetadata directory, CancellationToken cancellationToken)
            => await TryDecryptIdBackupAsync(content, cancellationToken).ConfigureAwait(false) is { } id
                && !id.AsSpan().SequenceEqual(DirectoryMetadataImpl.Cast(directory).DirIdBytes());

        /// <summary>The ID in the dirid.c9r of a content directory; null if that is missing or damaged.</summary>
        private async Task<byte[]?> TryDecryptIdBackupAsync(string content, CancellationToken cancellationToken)
        {
            byte[]? encrypted = await TryReadSmallFileAsync(StoragePaths.Combine(content, CryptomatorFolderFiles.DirectoryIdBackup), MaxIdBackupSize, cancellationToken).ConfigureAwait(false);
            if (encrypted is null)
            {
                return null;
            }

            try
            {
                using var decrypting = vault.GetDecryptingStream(new MemoryStream(encrypted));
                using var cleartext = new MemoryStream();
                await decrypting.CopyToAsync(cleartext, cancellationToken).ConfigureAwait(false);
                return cleartext.ToArray();
            }
            catch (Exception ex) when (ex is CryptoException or InvalidDataException or EndOfStreamException or IOException)
            {
                return null; // damaged
            }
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

        private async Task<byte[]?> TryReadSmallFileAsync(string file, long maxSize, CancellationToken cancellationToken)
        {
            FileObject? info = await storage.TryGetFileInfoAsync(file, cancellationToken).ConfigureAwait(false);
            return info is { IsDirectory: false } && info.Size > 0 && info.Size <= maxSize
                ? await StorageFileContent.ReadAsync(storage, file, info.Size, cancellationToken).ConfigureAwait(false)
                : null;
        }
    }
}
