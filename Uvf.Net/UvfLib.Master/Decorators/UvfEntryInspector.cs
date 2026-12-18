using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Finds out what is stored under an encrypted name. An error of the storage is never taken for "nothing there": it
    /// is thrown. No message has a cleartext name.
    /// </summary>
    internal sealed class UvfEntryInspector(IStorage storage, VaultHandler vault, NameShortening shortening)
    {
        public async Task<UvfEntry> FindAsync(UvfNode node, CancellationToken cancellationToken)
        {
            FileObject? stored = shortening.CanStore(node.CiphertextName)
                ? await storage.TryGetFileInfoAsync(node.StoredPath, cancellationToken).ConfigureAwait(false)
                : null;
            if (stored is null)
            {
                return new UvfEntry(UvfEntryKind.None);
            }

            return stored.IsDirectory
                ? await LookIntoFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false) with { Stored = stored }
                : new UvfEntry(UvfEntryKind.File, stored);
        }

        /// <summary>The directory stored at the node, or null if there is none that can be entered.</summary>
        /// <exception cref="IOException">Its dir.uvf cannot be read.</exception>
        public async Task<DirectoryMetadata?> TryReadDirectoryAsync(UvfNode node, CancellationToken cancellationToken)
        {
            if (!shortening.CanStore(node.CiphertextName))
            {
                return null;
            }

            UvfEntry entry = await LookIntoFolderAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
            return entry.Kind == UvfEntryKind.DamagedDirectory
                ? throw new IOException($"The metadata of a directory cannot be decrypted: {node.StoredPath}")
                : entry.Metadata;
        }

        /// <summary>What a folder is. One that does not exist counts as a leftover.</summary>
        public async Task<UvfEntry> LookIntoFolderAsync(string folder, CancellationToken cancellationToken)
        {
            string dirFile = StoragePaths.Combine(folder, UvfFolderFiles.Directory);
            FileObject? directory = await storage.TryGetFileInfoAsync(dirFile, cancellationToken).ConfigureAwait(false);
            bool isSymlink = await ExistsAsync(StoragePaths.Combine(folder, UvfFolderFiles.Symlink), cancellationToken).ConfigureAwait(false);
            if (directory is null)
            {
                return new UvfEntry(isSymlink ? UvfEntryKind.Symlink : UvfEntryKind.Leftover);
            }

            if (isSymlink)
            {
                return new UvfEntry(UvfEntryKind.Ambiguous);
            }

            DirectoryMetadata? metadata = await TryReadMetadataAsync(dirFile, directory, cancellationToken).ConfigureAwait(false);
            return new UvfEntry(metadata is null ? UvfEntryKind.DamagedDirectory : UvfEntryKind.Directory, Metadata: metadata);
        }

        /// <summary>The content of a dir.uvf, or of a temporary one; null if it cannot be decrypted.</summary>
        public async Task<DirectoryMetadata?> TryReadMetadataAsync(string dirFile, FileObject info, CancellationToken cancellationToken)
        {
            if (info.IsDirectory || info.Size > UvfFolderFiles.MaxSize)
            {
                return null;
            }

            byte[] content = await StorageFileContent.ReadAsync(storage, dirFile, info.Size, cancellationToken).ConfigureAwait(false);
            try
            {
                return vault.DecryptDirectoryMetadata(content);
            }
            catch (Exception ex) when (ex is CryptoException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Whether a file, and not a folder, is stored at the path.</summary>
        public async Task<bool> IsFileAsync(string path, CancellationToken cancellationToken) =>
            await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is { IsDirectory: false };

        /// <summary>Whether a folder, and not a file, is stored at the path.</summary>
        public async Task<bool> IsFolderAsync(string path, CancellationToken cancellationToken) =>
            await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is { IsDirectory: true };

        /// <summary>Whether a file or folder is stored at the path.</summary>
        public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false) is not null;
    }
}
