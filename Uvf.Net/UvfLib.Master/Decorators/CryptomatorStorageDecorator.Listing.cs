using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class CryptomatorStorageDecorator
    {
        /// <summary>
        /// Reads directory contents and returns decrypted file/directory names. A folder with an encrypted name is listed
        /// only if it holds a dir.c9r or a symlink.c9r: one without is what an interrupted deletion leaves, or no entry of
        /// Cryptomator's at all. A directory that cannot be entered (its dir.c9r is damaged or its content directory is
        /// missing) is left out, as Cryptomator does.
        /// </summary>
        public override async Task<IEnumerable<FileObject>> ReadDirAsync(string virtualPath, bool readOnly = true, CancellationToken cancellationToken = default)
        {
            try
            {
                virtualPath = CryptomatorPath.Normalize(virtualPath);
                (string content, DirectoryMetadata metadata) = await FindContentToListAsync(virtualPath, cancellationToken).ConfigureAwait(false);
                if (!await _underlyingStorage.DirectoryExistsAsync(content, cancellationToken).ConfigureAwait(false))
                {
                    throw new DirectoryNotFoundException($"Content directory not found: {content}");
                }

                var entries = new List<FileObject>();
                foreach (FileObject item in await _underlyingStorage.ReadDirAsync(content, readOnly, cancellationToken).ConfigureAwait(false))
                {
                    FileObject? entry = await TryDescribeAsync(virtualPath, content, metadata, item, cancellationToken).ConfigureAwait(false);
                    if (entry is not null)
                    {
                        entries.Add(entry);
                    }
                }

                return entries;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to read a Cryptomator directory");
                throw;
            }
        }

        /// <summary>The content directory of a directory, and its ID.</summary>
        private async Task<(string Content, DirectoryMetadata Metadata)> FindContentToListAsync(string virtualPath, CancellationToken cancellationToken)
        {
            VaultPathResult found = await _cryptomatorTranslator.TranslateToStoragePathAsync(virtualPath).ConfigureAwait(false);
            if (virtualPath == PathNormalizer.VirtualRoot)
            {
                return (found.ContentDirectoryPath, _vault.GetRootDirectoryMetadata());
            }

            DirectoryMetadata metadata = await _cryptomatorTranslator.LoadDirectoryMetadataFromDirC9rAsync(found.StoragePath, cancellationToken).ConfigureAwait(false);
            return (_inspector.ContentPathOf(metadata), metadata);
        }

        /// <summary>The entry that a listed item of a content directory stands for; null for anything else.</summary>
        private async Task<FileObject?> TryDescribeAsync(
            string virtualPath, string content, DirectoryMetadata metadata, FileObject item, CancellationToken cancellationToken)
        {
            // MemoryStorage lists a file that it created by its whole path.
            string storedName = Path.GetFileName(item.Filename);
            if (IsMetadataFile(storedName))
            {
                return null;
            }

            (string Name, bool IsDirectory)? entry = storedName.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal) && item.IsDirectory
                ? await TryDescribeShortenedAsync(content, storedName, metadata, cancellationToken).ConfigureAwait(false)
                : storedName.EndsWith(CryptomatorFolderFiles.EncryptedSuffix, StringComparison.Ordinal)
                    ? await TryDescribeEncryptedAsync(content, storedName, metadata, item, cancellationToken).ConfigureAwait(false)
                    : null;
            if (entry is null)
            {
                return null;
            }

            string path = CryptomatorPath.Combine(virtualPath, entry.Value.Name);
            FileObject stored = entry.Value.IsDirectory ? item : await StoredFileOfAsync(content, storedName, item, cancellationToken).ConfigureAwait(false);
            return new FileObject(path)
            {
                IsDirectory = entry.Value.IsDirectory,
                Filename = entry.Value.Name,
                RealPath = path,
                VirtualPath = path,
                Size = entry.Value.IsDirectory ? 0 : CleartextSizeOf(stored.Size, storedName),
                CreationTime = stored.CreationTime,
                LastModified = stored.LastModified,
                LastAccessTime = stored.LastAccessTime,
                SC = this
            };
        }

        /// <summary>A .c9r file or folder: the name it decrypts to, and whether it is a directory; null if it is no entry.</summary>
        private async Task<(string Name, bool IsDirectory)?> TryDescribeEncryptedAsync(
            string content, string storedName, DirectoryMetadata metadata, FileObject item, CancellationToken cancellationToken)
        {
            string? name = _inspector.TryDecryptName(storedName, metadata);
            if (name is null)
            {
                // As Cryptomator, which logs such a name and leaves it out.
                _logger?.LogWarning("A name that does not decrypt is left out of the listing: {CiphertextName}", storedName);
                return null;
            }

            if (item.IsDirectory && !await HoldsEntryAsync(StoragePaths.Combine(content, storedName), cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return (name, item.IsDirectory);
        }

        /// <summary>Whether a .c9r folder holds a directory that can be entered, or a symbolic link.</summary>
        private async Task<bool> HoldsEntryAsync(string folder, CancellationToken cancellationToken)
        {
            string dirFile = StoragePaths.Combine(folder, CryptomatorFolderFiles.Directory);
            return await _underlyingStorage.FileExistsAsync(dirFile, cancellationToken).ConfigureAwait(false)
                ? await CanBeEnteredAsync(dirFile, cancellationToken).ConfigureAwait(false)
                : await _underlyingStorage.FileExistsAsync(StoragePaths.Combine(folder, CryptomatorFolderFiles.Symlink), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether the directory of a dir.c9r can be entered, by the rule of <see cref="DirectoryExistsAsync"/>. As in cryptofs
        /// (BrokenDirectoryFilter), a directory whose dir.c9r is damaged or whose content directory is missing is left out.
        /// </summary>
        private async Task<bool> CanBeEnteredAsync(string dirFile, CancellationToken cancellationToken)
        {
            DirectoryMetadata? metadata = await _inspector.TryReadDirectoryIdAsync(dirFile, cancellationToken).ConfigureAwait(false);

            if (metadata is null || !await _underlyingStorage.DirectoryExistsAsync(_inspector.ContentPathOf(metadata), cancellationToken).ConfigureAwait(false))
            {
                _logger?.LogWarning("A broken directory is left out of the listing: {CiphertextName}", Path.GetFileName(StoragePaths.DirectoryOf(dirFile)));
                return false;
            }

            return true;
        }

        /// <summary>
        /// A .c9s folder: the name in its name.c9s, and whether it holds a directory rather than a file. A name.c9s that is
        /// missing or does not decrypt leaves the folder out; a storage error is thrown, as for a .c9r folder.
        /// </summary>
        private async Task<(string Name, bool IsDirectory)?> TryDescribeShortenedAsync(
            string content, string storedName, DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string? name = await TryReadShortenedNameAsync(content, storedName, metadata, cancellationToken).ConfigureAwait(false);
            if (name is null)
            {
                return null;
            }

            string folder = StoragePaths.Combine(content, storedName);
            if (await _underlyingStorage.FileExistsAsync(StoragePaths.Combine(folder, CryptomatorFolderFiles.Contents), cancellationToken).ConfigureAwait(false))
            {
                return (name, false);
            }

            string dirFile = StoragePaths.Combine(folder, CryptomatorFolderFiles.Directory);
            if (await _underlyingStorage.FileExistsAsync(dirFile, cancellationToken).ConfigureAwait(false))
            {
                return await CanBeEnteredAsync(dirFile, cancellationToken).ConfigureAwait(false) ? (name, true) : null;
            }

            _logger?.LogWarning("Shortened directory {ShortenedName} contains neither contents.c9r nor dir.c9r", storedName);
            return null;
        }

        /// <summary>
        /// The cleartext name of a .c9s folder; null if its name.c9s is missing, empty, larger than cryptofs reads, or does
        /// not decrypt. Anything else that goes wrong while it is read, such as a storage error of any type (SSH.NET's are no
        /// <see cref="IOException"/>, a storage may throw an <see cref="ArgumentException"/>), is thrown, as for a .c9r
        /// folder: it says nothing about the entry.
        /// </summary>
        private async Task<string?> TryReadShortenedNameAsync(
            string content, string storedName, DirectoryMetadata metadata, CancellationToken cancellationToken)
        {
            string longName;
            try
            {
                longName = await ReadOriginalFilenameFromShortenedDirectoryAsync(content, storedName, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
            {
                _logger?.LogWarning(ex, "The name file of a shortened item is missing or unusable: {ShortenedName}", storedName);
                return null;
            }

            try
            {
                return await DecryptShortenedFilenameAsync(storedName, longName, metadata, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or CryptoException or ArgumentException or FormatException)
            {
                _logger?.LogWarning(ex, "Failed to decrypt shortened item name: {ShortenedName}", storedName);
                return null;
            }
        }

        /// <summary>
        /// The file with the ciphertext of a listed file: the .c9r itself, or the contents.c9r in its .c9s folder. Its size
        /// and its times are those of the file, as in Cryptomator and in <see cref="TryGetFileInfoAsync"/>.
        /// </summary>
        private async Task<FileObject> StoredFileOfAsync(string content, string storedName, FileObject item, CancellationToken cancellationToken)
            => storedName.EndsWith(CryptomatorFolderFiles.ShortenedSuffix, StringComparison.Ordinal)
                ? await _underlyingStorage.GetFileInfoAsync(StoragePaths.Combine(content, storedName, CryptomatorFolderFiles.Contents), cancellationToken).ConfigureAwait(false)
                : item;

        /// <summary>
        /// Checks if a filename is a metadata file that should be skipped during directory enumeration.
        /// </summary>
        private bool IsMetadataFile(string filename)
        {
            return filename is CryptomatorFolderFiles.DirectoryIdBackup or CryptomatorFolderFiles.Directory
                || filename == _vault.GetDirectoryMetadataFilename();
        }
    }
}
