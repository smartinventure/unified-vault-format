using StorageLib.Abstractions;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Finds the files in a vault that need a seed which is not known. Only the general header at the beginning of each file
    /// is read. The seed ID in it is not authenticated, so a damaged file can be among the results.
    /// </summary>
    /// <remarks>
    /// A link of the file system at or below "d" (see <see cref="StorageLinks"/>) is an error, like every error of the
    /// storage: the vault reads through links, but what they lead to is not looked at, so the result would be incomplete.
    /// Storages that show the target in place of a link can't tell; there, the target is looked at like a folder of the vault.
    /// </remarks>
    internal sealed class UvfSeedIdScan(IStorage storage, string vaultBasePath)
    {
        private const string FileExtension = Constants.UVF_FILE_EXT;
        private const int MaxExamples = 5;

        // d/XX/YYYY/entry. Deeper folders can only appear through links that the storage does not show, maybe without end.
        private const int MaxFolderDepth = 3;

        private static readonly string s_dataFolder = Constants.VAULT_DIR_PREFIX.TrimEnd('/');

        private readonly StorageLinks _links = new(storage, vaultBasePath);

        /// <summary>Looks at all content files, dir.uvf and symlink.uvf files. Others are ignored.</summary>
        /// <param name="knownSeedIds">The IDs of the known seeds.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <returns>The number of files with another seed ID, and the paths of a few of them relative to the vault's folder.</returns>
        /// <exception cref="IOException">The storage failed, or there is a link, so the result would be incomplete.</exception>
        public async Task<(long Count, IReadOnlyList<string> Examples)> FindUnknownAsync(
            IReadOnlySet<int> knownSeedIds, CancellationToken cancellationToken)
        {
            await _links.EnsureNoLinkedFolderAsync(StoragePath(s_dataFolder), cancellationToken).ConfigureAwait(false);
            long count = 0;
            var examples = new List<string>();
            var folders = new Stack<(string Path, int Depth)>();
            folders.Push((s_dataFolder, 0));
            while (folders.TryPop(out (string Path, int Depth) folder))
            {
                foreach (FileObject item in await ListAsync(folder.Path, cancellationToken).ConfigureAwait(false))
                {
                    string path = folder.Path + "/" + NameOf(item);
                    if (item.IsDirectory)
                    {
                        if (_links.AreRecognized || folder.Depth < MaxFolderDepth)
                        {
                            folders.Push((path, folder.Depth + 1));
                        }

                        continue;
                    }

                    int? seedId = await TryReadSeedIdAsync(StoragePath(path), item.Size, cancellationToken).ConfigureAwait(false);
                    if (seedId is null || knownSeedIds.Contains(seedId.Value))
                    {
                        continue;
                    }

                    count++;
                    if (examples.Count < MaxExamples)
                    {
                        examples.Add(path);
                    }
                }
            }

            return (count, examples);
        }

        /// <summary>The folders in a folder and the files that can have a header.</summary>
        /// <exception cref="IOException">An entry is a link, or the storage can't address it.</exception>
        private async Task<List<FileObject>> ListAsync(string folder, CancellationToken cancellationToken)
        {
            var found = new List<FileObject>();
            foreach (FileObject item in await storage.ReadDirAsync(StoragePath(folder), readOnly: true, cancellationToken).ConfigureAwait(false))
            {
                // Before the name is looked at: SFTP lists a link to a folder as a file.
                string name = NameOf(item);
                StorageLinks.EnsureAddressable(StoragePath(folder), item);
                if (await _links.IsLinkAsync(StoragePath(folder + "/" + name), item, cancellationToken).ConfigureAwait(false))
                {
                    throw new IOException(
                        $"The vault contains a link of the file system, behind which no search for newer files is done. Remove it and try again: {folder}/{name}");
                }

                if (item.IsDirectory || (name.EndsWith(FileExtension, StringComparison.Ordinal) && !NameShortening.IsSidecar(name)))
                {
                    found.Add(item);
                }
            }

            return found;
        }

        /// <summary>The seed ID in the general header, or null if the file does not have one.</summary>
        private async Task<int?> TryReadSeedIdAsync(string path, long size, CancellationToken cancellationToken)
        {
            if (size < FileHeaderImpl.UVF_GENERAL_HEADERS_LEN)
            {
                return null;
            }

            byte[] header = await StorageFileContent.ReadAsync(
                storage, path, FileHeaderImpl.UVF_GENERAL_HEADERS_LEN, cancellationToken).ConfigureAwait(false);
            return header.AsSpan().StartsWith(Constants.UVF_MAGIC_BYTES) ? SeedId.FromDigest(header.AsSpan(FileHeaderImpl.SEED_ID_POS)) : null;
        }

        private string StoragePath(string path) => PathNormalizer.CombineWithMountPoint(vaultBasePath, path);

        // MemoryStorage calls a file by its whole path.
        private static string NameOf(FileObject item) => item.Filename[(item.Filename.LastIndexOf('/') + 1)..];
    }
}
