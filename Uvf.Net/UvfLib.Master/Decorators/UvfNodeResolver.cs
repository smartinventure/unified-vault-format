using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Finds the place in the storage for a path in a UVF vault. Every stored path is built here. Directories are entered
    /// through the dir.uvf in their parent; the copy in the content directory is for recovery only.
    /// </summary>
    internal sealed class UvfNodeResolver(VaultHandler vault, string vaultBasePath, NameShortening shortening, UvfEntryInspector inspector)
    {
        /// <summary>The folder with the entries of a directory.</summary>
        public string ContentPath(DirectoryMetadata directory) => StoragePaths.Combine(vaultBasePath, vault.GetDirectoryPath(directory));

        /// <summary>The node for an encrypted name in a directory.</summary>
        public UvfNode NodeOf(DirectoryMetadata parent, string ciphertextName)
        {
            string content = ContentPath(parent);
            return new UvfNode(content, ciphertextName, StoragePaths.Combine(content, shortening.StoredName(ciphertextName)), parent);
        }

        /// <summary>Finds the node for a path other than the root.</summary>
        /// <param name="virtualPath">The path.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <param name="passed">Gets the content directories of the parents, the root's first.</param>
        /// <exception cref="DirectoryNotFoundException">The parent directory does not exist.</exception>
        /// <exception cref="InvalidNameException">No entry can have such a name.</exception>
        public async Task<UvfNode> ResolveAsync(string virtualPath, CancellationToken cancellationToken, ICollection<string>? passed = null)
        {
            string[] names = UvfPath.Split(virtualPath);
            if (names.Length == 0)
            {
                throw new ArgumentException("The root has no name.", nameof(virtualPath));
            }

            DirectoryMetadata parent = await WalkAsync(names[..^1], passed, cancellationToken).ConfigureAwait(false);
            return NodeOf(parent, vault.EncryptFilename(names[^1], parent));
        }

        /// <summary>Finds a directory, which can be the root.</summary>
        /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
        /// <exception cref="InvalidNameException">No entry can have such a name.</exception>
        public Task<DirectoryMetadata> ResolveDirectoryAsync(string virtualPath, CancellationToken cancellationToken)
            => WalkAsync(UvfPath.Split(virtualPath), passed: null, cancellationToken);

        /// <summary>Checks, without asking the storage, that a new entry can have this path.</summary>
        /// <exception cref="InvalidNameException">A name is not allowed.</exception>
        /// <exception cref="PathTooLongException">The encrypted name is too long.</exception>
        public void EnsureStorable(string virtualPath)
        {
            // The length of an encrypted name does not depend on the directory.
            DirectoryMetadata anyDirectory = vault.GetRootDirectoryMetadata();
            foreach (string name in UvfPath.Split(virtualPath))
            {
                EnsureStorable(NodeOf(anyDirectory, vault.EncryptFilename(name, anyDirectory)));
            }
        }

        /// <exception cref="PathTooLongException">The encrypted name is too long.</exception>
        public void EnsureStorable(UvfNode node)
        {
            if (!shortening.CanStore(node.CiphertextName))
            {
                throw new PathTooLongException("The encrypted name is too long.");
            }
        }

        private async Task<DirectoryMetadata> WalkAsync(string[] names, ICollection<string>? passed, CancellationToken cancellationToken)
        {
            DirectoryMetadata current = vault.GetRootDirectoryMetadata();
            passed?.Add(ContentPath(current));
            foreach (string name in names)
            {
                UvfNode node = NodeOf(current, vault.EncryptFilename(name, current));
                current = await inspector.TryReadDirectoryAsync(node, cancellationToken).ConfigureAwait(false)
                    ?? throw new DirectoryNotFoundException($"There is no directory at {node.StoredPath}");
                passed?.Add(ContentPath(current));
            }

            return current;
        }
    }
}
