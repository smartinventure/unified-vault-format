using System.Text;
using StorageLib.Abstractions;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Reads and writes the sidecars, the files that hold the long names of shortened nodes. They are not authenticated,
    /// so a name counts only if it has the hash the sidecar is named after.
    /// </summary>
    internal sealed class ShortenedNameStore(IStorage storage, NameShortening shortening)
    {
        private const int MaxCachedCharacters = 4 * 1024 * 1024;

        private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        // From the name hash to the name. The hash determines the name, so an entry can never become wrong, whatever
        // other clients do. Whether the sidecar still exists is not answered from here.
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private int _cachedCharacters;

        /// <summary>
        /// Makes sure that the name of a node can be found, if it is long. Must be called before the node is created. The
        /// file is flushed to the disk: a power failure must not leave a node without a name.
        /// </summary>
        public async Task WriteSidecarAsync(UvfNode node, CancellationToken cancellationToken)
        {
            if (!shortening.IsLong(node.CiphertextName))
            {
                return;
            }

            string hash = NameShortening.NameHash(node.CiphertextName);
            string path = SidecarPath(node.ParentContentPath, hash);
            FileObject? existing = await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            if (existing is not null && await ReadNameAsync(path, hash, existing, cancellationToken).ConfigureAwait(false) is not null)
            {
                return;
            }

            byte[] content = StrictUtf8.GetBytes(node.CiphertextName);
            await StorageFileContent.WriteToDiskAsync(storage, path, content, cancellationToken).ConfigureAwait(false);
            Remember(hash, node.CiphertextName);
        }

        /// <summary>Deletes the sidecar of a node that was moved or deleted. Does nothing if the node is there.</summary>
        public async Task DeleteSidecarAsync(UvfNode node, CancellationToken cancellationToken)
        {
            if (!shortening.IsLong(node.CiphertextName)
                || await storage.TryGetFileInfoAsync(node.StoredPath, cancellationToken).ConfigureAwait(false) is not null)
            {
                return;
            }

            try
            {
                string path = SidecarPath(node.ParentContentPath, NameShortening.NameHash(node.CiphertextName));
                await storage.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                // That is the aim.
            }
        }

        /// <summary>The long name with this hash, or null if there is no sidecar that proves it.</summary>
        /// <param name="contentPath">The directory's content directory.</param>
        /// <param name="nameHash">The hash in the node's stored name.</param>
        /// <param name="listed">The sidecar, if a listing showed it.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="IOException">The storage failed.</exception>
        public async Task<string?> TryReadOriginalAsync(
            string contentPath, string nameHash, FileObject? listed, CancellationToken cancellationToken)
        {
            string path = SidecarPath(contentPath, nameHash);
            FileObject? sidecar = listed ?? await storage.TryGetFileInfoAsync(path, cancellationToken).ConfigureAwait(false);
            if (sidecar is null)
            {
                return null;
            }

            string? cached = Recall(nameHash);
            if (cached is not null && !sidecar.IsDirectory && sidecar.Size == StrictUtf8.GetByteCount(cached))
            {
                return cached;
            }

            try
            {
                return await ReadNameAsync(path, nameHash, sidecar, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null; // deleted since it was listed
            }
        }

        /// <summary>Where the name of a node is kept; null if it is not long.</summary>
        public string? SidecarOf(UvfNode node) => shortening.IsLong(node.CiphertextName)
            ? SidecarPath(node.ParentContentPath, NameShortening.NameHash(node.CiphertextName))
            : null;

        private static string SidecarPath(string contentPath, string nameHash)
            => StoragePaths.Combine(contentPath, NameShortening.SidecarNameOfHash(nameHash));

        private async Task<string?> ReadNameAsync(string path, string nameHash, FileObject info, CancellationToken cancellationToken)
        {
            if (info.IsDirectory || info.Size is <= 0 or > NameShortening.MaxNameBytes)
            {
                return null;
            }

            byte[] content = await StorageFileContent.ReadAsync(storage, path, info.Size, cancellationToken).ConfigureAwait(false);
            string name;
            try
            {
                name = StrictUtf8.GetString(content);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }

            if (!shortening.IsLong(name) || !string.Equals(NameShortening.NameHash(name), nameHash, StringComparison.Ordinal))
            {
                return null;
            }

            Remember(nameHash, name);
            return name;
        }

        private string? Recall(string nameHash)
        {
            lock (_names)
            {
                return _names.GetValueOrDefault(nameHash);
            }
        }

        private void Remember(string nameHash, string name)
        {
            lock (_names)
            {
                if (_cachedCharacters + name.Length > MaxCachedCharacters)
                {
                    _names.Clear();
                    _cachedCharacters = 0;
                }

                if (_names.TryAdd(nameHash, name))
                {
                    _cachedCharacters += name.Length;
                }
            }
        }
    }
}
