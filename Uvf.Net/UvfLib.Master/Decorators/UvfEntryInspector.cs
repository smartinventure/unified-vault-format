using StorageLib.Abstractions;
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

        /// <param name="filePath">Where the entry is stored if it is a file. Differs from the other path for long names.</param>
        /// <param name="referenceFolder">Where the entry is stored if it is a directory or a symlink.</param>
        /// <param name="cancellationToken">Cancels the check.</param>
        /// <exception cref="IOException">The folder has a dir.uvf that cannot be read, or also a symlink.uvf.</exception>
        public async Task<UvfEntryKind> GetKindAsync(string filePath, string referenceFolder, CancellationToken cancellationToken)
        {
            if (await IsFileAsync(filePath, cancellationToken).ConfigureAwait(false))
            {
                return UvfEntryKind.File;
            }

            FileObject? folder = await _storage.TryGetFileInfoAsync(referenceFolder, cancellationToken).ConfigureAwait(false);
            if (folder is null)
            {
                return UvfEntryKind.None;
            }

            if (!folder.IsDirectory)
            {
                return UvfEntryKind.File;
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
                await EnsureReadableAsync(dirFile, cancellationToken).ConfigureAwait(false);
                return UvfEntryKind.Directory;
            }

            return isSymlink ? UvfEntryKind.Symlink : UvfEntryKind.Leftover;
        }

        /// <summary>Whether a file, and not a folder, is stored at the path.</summary>
        public async Task<bool> IsFileAsync(string filePath, CancellationToken cancellationToken) =>
            await _storage.TryGetFileInfoAsync(filePath, cancellationToken).ConfigureAwait(false) is { IsDirectory: false };

        private async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            await _storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is not null;

        private async Task EnsureReadableAsync(string dirFile, CancellationToken cancellationToken)
        {
            try
            {
                byte[] content = await Common.StorageFileContent.ReadAsync(_storage, dirFile, cancellationToken).ConfigureAwait(false);
                _vault.DecryptDirectoryMetadata(content);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new IOException($"A directory exists, but its metadata cannot be read: {dirFile}", ex);
            }
        }
    }
}
