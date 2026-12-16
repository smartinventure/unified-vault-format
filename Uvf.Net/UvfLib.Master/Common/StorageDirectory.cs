// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using StorageLib.Abstractions;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Creates storage directories together with missing parents. Not every backend does that on its
    /// own (a local disk does, an in-memory or object storage may not), and vault content directories
    /// are nested (<c>d/XX/YYYY…</c>).
    /// </summary>
    internal static class StorageDirectory
    {
        public static async Task CreateWithParentsAsync(IStorage storage, string directoryPath, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(storage);
            ArgumentException.ThrowIfNullOrEmpty(directoryPath);

            string normalized = directoryPath.Replace('\\', '/').TrimEnd('/');
            await EnsureParentAsync(storage, normalized, cancellationToken).ConfigureAwait(false);
            await storage.CreateDirectoryAsync(normalized, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Deletes a folder with everything in it. Not every backend does that on its own: some refuse to delete a folder
        /// that is not empty.
        /// </summary>
        public static async Task DeleteTreeAsync(IStorage storage, string directoryPath, CancellationToken cancellationToken)
        {
            foreach (FileObject item in await storage.ReadDirAsync(directoryPath, readOnly: true, cancellationToken).ConfigureAwait(false))
            {
                string path = Path.Combine(directoryPath, item.Filename);
                await (item.IsDirectory
                    ? DeleteTreeAsync(storage, path, cancellationToken)
                    : storage.DeleteAsync(path, cancellationToken)).ConfigureAwait(false);
            }

            await storage.DeleteDirectoryAsync(directoryPath, cancellationToken).ConfigureAwait(false);
        }

        private static async Task EnsureParentAsync(IStorage storage, string normalizedPath, CancellationToken cancellationToken)
        {
            int lastSlash = normalizedPath.LastIndexOf('/');
            if (lastSlash <= 0)
            {
                return;
            }

            string parent = normalizedPath[..lastSlash];
            if (await storage.DirectoryExistsAsync(parent, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            await EnsureParentAsync(storage, parent, cancellationToken).ConfigureAwait(false);
            await storage.CreateDirectoryAsync(parent, cancellationToken).ConfigureAwait(false);
        }
    }
}
