using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Finds out what is stored under an encrypted name before something is created, replaced or deleted there. Unlike
    /// the "exists" checks, an error is never taken for "nothing there": it is thrown. No message has a cleartext name.
    /// </summary>
    internal sealed class UvfEntryInspector
    {
        private readonly IStorage _storage;
        private readonly VaultHandler _vault;

        public UvfEntryInspector(IStorage storage, VaultHandler vault)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        }

        /// <exception cref="IOException">The folder has a dir.uvf that cannot be read, or also a symlink.uvf.</exception>
        public async Task<UvfEntry> FindAsync(UvfEntryLocation location, CancellationToken cancellationToken)
        {
            if (UvfEntryLocation.IsStorableName(location.FilePath)
                && await IsFileAsync(location.FilePath, cancellationToken).ConfigureAwait(false))
            {
                return new UvfEntry(UvfEntryKind.File);
            }

            string referenceFolder = location.ReferenceFolder;
            FileObject? folder = location.CanBeFolder
                ? await _storage.TryGetFileInfoAsync(referenceFolder, cancellationToken).ConfigureAwait(false)
                : null;
            if (folder is null)
            {
                return new UvfEntry(UvfEntryKind.None);
            }

            if (!folder.IsDirectory)
            {
                return new UvfEntry(UvfEntryKind.File);
            }

            string dirFile = Path.Combine(referenceFolder, _vault.GetDirectoryMetadataFilename());
            string symlinkFile = Path.Combine(referenceFolder, _vault.GetSymlinkMetadataFilename());
            bool isDirectory = await ExistsAsync(dirFile, cancellationToken).ConfigureAwait(false);
            bool isSymlink = await ExistsAsync(symlinkFile, cancellationToken).ConfigureAwait(false);
            if (isDirectory && isSymlink)
            {
                throw new IOException($"The entry is both a directory and a symlink: {referenceFolder}");
            }

            if (isDirectory)
            {
                return new UvfEntry(UvfEntryKind.Directory, await ReadMetadataAsync(dirFile, cancellationToken).ConfigureAwait(false));
            }

            return new UvfEntry(isSymlink ? UvfEntryKind.Symlink : UvfEntryKind.Leftover);
        }

        /// <summary>Whether a file, and not a folder, is stored at the path.</summary>
        public async Task<bool> IsFileAsync(string filePath, CancellationToken cancellationToken) =>
            await _storage.TryGetFileInfoAsync(filePath, cancellationToken).ConfigureAwait(false) is { IsDirectory: false };

        /// <summary>Whether a file or folder is stored at the path.</summary>
        public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            await _storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is not null;

        private async Task<DirectoryMetadata> ReadMetadataAsync(string dirFile, CancellationToken cancellationToken)
        {
            try
            {
                byte[] content = await Common.StorageFileContent.ReadAsync(_storage, dirFile, cancellationToken).ConfigureAwait(false);
                return _vault.DecryptDirectoryMetadata(content);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException($"A directory exists, but its metadata cannot be read: {dirFile}", ex);
            }
        }
    }
}
