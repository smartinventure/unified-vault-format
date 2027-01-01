using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Lists the entries of a UVF directory. An entry that the specification rejects is left out and logged, with its
    /// stored name only. An error of the storage is thrown: the listing would be incomplete.
    /// </summary>
    internal sealed class UvfDirectoryReader(
        IStorage storage,
        VaultHandler vault,
        StorageLinks links,
        NameShortening shortening,
        UvfNodeResolver resolver,
        ShortenedNameStore longNames,
        SyncConflictResolver conflicts,
        ILogger? logger)
    {
        private const string MissingName = "NoValidSidecar";

        // Looking into a folder costs one call. A few at a time keep large directories fast, also on remote storages.
        private const int FoldersAtOnce = 4;

        /// <exception cref="DirectoryNotFoundException">The content directory does not exist.</exception>
        public async Task<List<UvfListedEntry>> ReadAsync(DirectoryMetadata directory, CancellationToken cancellationToken)
        {
            string contentPath = resolver.ContentPath(directory);
            FileObject[] found = (await storage.ReadDirAsync(contentPath, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray();
            if (found.Length == 0 && await storage.TryGetFileInfoAsync(contentPath, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new DirectoryNotFoundException($"The content directory is missing: {contentPath}");
            }

            Dictionary<string, FileObject> sidecars = FindSidecars(found);
            var entries = new List<UvfListedEntry>(found.Length - sidecars.Count);
            foreach (FileObject item in found)
            {
                if (item.Filename == UvfFolderFiles.Directory || UvfFolderFiles.IsTemporary(item.Filename) || sidecars.ContainsKey(item.Filename))
                {
                    continue;
                }

                if (await TryReadEntryAsync(directory, contentPath, item, sidecars, cancellationToken).ConfigureAwait(false) is { } entry)
                {
                    entries.Add(entry);
                }
            }

            await FindFolderKindsAsync(contentPath, entries, cancellationToken).ConfigureAwait(false);
            entries.RemoveAll(entry => entry.Kind is not (UvfEntryKind.File or UvfEntryKind.Directory or UvfEntryKind.Symlink));
            return entries;
        }

        /// <summary>
        /// Whether a listing accepts the name of an entry: it is stored in the canonical form and decrypts in this
        /// directory. Only then the entry belongs to the directory. One that a sync service duplicated or that was copied
        /// from elsewhere does not, although its dir.uvf may be valid.
        /// </summary>
        /// <param name="directory">The directory.</param>
        /// <param name="item">The entry as found in its content directory.</param>
        /// <param name="sidecars">See <see cref="FindSidecars"/>.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        public async Task<bool> IsNameAcceptedAsync(
            DirectoryMetadata directory, FileObject item, Dictionary<string, FileObject> sidecars, CancellationToken cancellationToken)
        {
            string? ciphertextName = await FindCiphertextNameAsync(
                resolver.ContentPath(directory), item, sidecars, cancellationToken).ConfigureAwait(false);
            return ciphertextName is not null
                && shortening.StoredName(ciphertextName) == item.Filename
                && TryDecryptName(directory, ciphertextName, item) is not null;
        }

        /// <summary>The name of the entry that is stored under a name in a directory; null if a listing does not accept it.</summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<string?> TryReadNameAsync(DirectoryMetadata directory, string storedName, CancellationToken cancellationToken)
        {
            var item = new FileObject(storedName) { Filename = storedName };
            string? ciphertextName = await FindCiphertextNameAsync(
                resolver.ContentPath(directory), item, new Dictionary<string, FileObject>(), cancellationToken).ConfigureAwait(false);
            return ciphertextName is not null && shortening.StoredName(ciphertextName) == storedName
                ? TryDecryptName(directory, ciphertextName, item)
                : null;
        }

        /// <summary>
        /// Whether a file is what creating an entry with a long name writes first, and leaves behind if it is interrupted:
        /// a sidecar under its exact name (no copy of a sync service) that is empty or holds a name with its hash.
        /// </summary>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<bool> IsSidecarOfInterruptedCreationAsync(string contentPath, FileObject item, CancellationToken cancellationToken)
            => shortening.IsEnabled
                && !item.IsDirectory
                && NameShortening.NodeOfSidecar(item.Filename) is { } node
                && NameShortening.TryParseShortened(node, out string? hash, out _)
                && (item.Size == 0
                    || await longNames.TryReadOriginalAsync(contentPath, hash, item, cancellationToken).ConfigureAwait(false) is not null);

        /// <summary>The sidecars in a content directory, by their names.</summary>
        public Dictionary<string, FileObject> FindSidecars(IEnumerable<FileObject> found) => shortening.IsEnabled
            ? found.Where(item => NameShortening.IsSidecar(item.Filename)).ToDictionary(item => item.Filename, StringComparer.Ordinal)
            : new Dictionary<string, FileObject>();

        /// <summary>Decrypts the name. What a folder is remains open: its kind is None.</summary>
        private async Task<UvfListedEntry?> TryReadEntryAsync(
            DirectoryMetadata directory,
            string contentPath,
            FileObject item,
            Dictionary<string, FileObject> sidecars,
            CancellationToken cancellationToken)
        {
            string? ciphertextName = await FindCiphertextNameAsync(contentPath, item, sidecars, cancellationToken).ConfigureAwait(false);
            if (ciphertextName is null)
            {
                LogSkipped(item, MissingName);
                return null;
            }

            string storedName = shortening.StoredName(ciphertextName);
            if (storedName == item.Filename)
            {
                return CreateEntry(directory, ciphertextName, storedName, item);
            }

            // Renaming a link may rename what it points to. The name must at least prove that this is an entry of the directory.
            if ((!links.AreRecognized && TryDecryptName(directory, ciphertextName, item) is null)
                || !await TryResolveConflictAsync(resolver.NodeOf(directory, ciphertextName), item, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return CreateEntry(directory, ciphertextName, storedName, item);
        }

        private UvfListedEntry? CreateEntry(DirectoryMetadata directory, string ciphertextName, string storedName, FileObject item)
            => TryDecryptName(directory, ciphertextName, item) is { } name
                ? new UvfListedEntry(name, item.IsDirectory ? UvfEntryKind.None : UvfEntryKind.File, item, storedName)
                : null;

        private string? TryDecryptName(DirectoryMetadata directory, string ciphertextName, FileObject item)
        {
            try
            {
                return vault.DecryptFilename(ciphertextName, directory);
            }
            catch (Exception ex) when (ex is CryptoException or ArgumentException)
            {
                LogSkipped(item, ex.GetType().Name);
                return null;
            }
        }

        private async Task FindFolderKindsAsync(string contentPath, List<UvfListedEntry> entries, CancellationToken cancellationToken)
        {
            int[] folders = Enumerable.Range(0, entries.Count).Where(i => entries[i].Stored.IsDirectory).ToArray();
            foreach (int[] group in folders.Chunk(FoldersAtOnce))
            {
                UvfEntryKind[] kinds = await Task.WhenAll(group.Select(
                    i => ReadFolderKindAsync(StoragePaths.Combine(contentPath, entries[i].StoredName), cancellationToken))).ConfigureAwait(false);
                for (int i = 0; i < group.Length; i++)
                {
                    UvfListedEntry entry = entries[group[i]] with { Kind = kinds[i] };
                    entries[group[i]] = entry;
                    if (entry.Kind is UvfEntryKind.Leftover or UvfEntryKind.Ambiguous)
                    {
                        LogSkipped(entry.Stored, entry.Kind.ToString());
                    }
                }
            }
        }

        /// <summary>The name as it was before it was shortened, with the suffix a sync service added to the stored name.</summary>
        private async Task<string?> FindCiphertextNameAsync(
            string contentPath, FileObject item, Dictionary<string, FileObject> sidecars, CancellationToken cancellationToken)
        {
            if (!shortening.IsEnabled || !NameShortening.TryParseShortened(item.Filename, out string? hash, out string? suffix))
            {
                return item.Filename;
            }

            FileObject? sidecar = sidecars.GetValueOrDefault(NameShortening.SidecarNameOfHash(hash));
            string? original = await longNames.TryReadOriginalAsync(contentPath, hash, sidecar, cancellationToken).ConfigureAwait(false);
            if (original is null || suffix.Length == 0)
            {
                return original;
            }

            int extension = original.LastIndexOf('.');
            return extension < 0 ? original + suffix : original.Insert(extension, suffix);
        }

        private async Task<bool> TryResolveConflictAsync(UvfNode node, FileObject item, CancellationToken cancellationToken)
        {
            try
            {
                await conflicts.StoreAsCanonicalAsync(node, item, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogSkipped(item, ex.GetType().Name);
                return false;
            }
        }

        /// <summary>One call for each folder. Whether a dir.uvf can be decrypted only shows when the directory is entered.</summary>
        private async Task<UvfEntryKind> ReadFolderKindAsync(string folder, CancellationToken cancellationToken)
        {
            try
            {
                FileObject[] files = (await storage.ReadDirAsync(folder, readOnly: true, cancellationToken).ConfigureAwait(false)).ToArray();
                bool isDirectory = files.Any(file => file.Filename == UvfFolderFiles.Directory);
                bool isSymlink = files.Any(file => file.Filename == UvfFolderFiles.Symlink);
                return (isDirectory, isSymlink) switch
                {
                    (true, true) => UvfEntryKind.Ambiguous,
                    (true, false) => UvfEntryKind.Directory,
                    (false, true) => UvfEntryKind.Symlink,
                    _ => UvfEntryKind.Leftover,
                };
            }
            catch (DirectoryNotFoundException)
            {
                return UvfEntryKind.None; // deleted since it was listed
            }
        }

        /// <summary>The message of an error is not logged, as it could describe the cleartext name.</summary>
        private void LogSkipped(FileObject item, string reason) =>
            logger?.LogWarning("Skipped a directory entry that cannot be read: {CiphertextName} ({ErrorType})", item.Filename, reason);
    }
}
