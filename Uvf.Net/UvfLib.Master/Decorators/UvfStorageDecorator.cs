using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Uvf;
using UvfLib.Master.Common;
using UvfLib.Vault;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The entries of a UVF vault as a storage. A file is stored in the content directory of its parent under its
    /// encrypted name. A directory or symlink is a folder there, with a dir.uvf or symlink.uvf; a directory's entries are
    /// in a content directory of its own, d/XX/YYYY. Long names are replaced by their hash, with the name in a sidecar.
    /// </summary>
    /// <remarks>
    /// Exceptions may contain the path that the caller gave; the log only gets stored names. An entry that breaks the
    /// specification counts as missing, but an error of the storage is always reported.
    /// </remarks>
    public partial class UvfStorageDecorator : CryptorStorageDecoratorBase
    {
        private readonly ILogger? _logger;
        private readonly NameShortening _shortening;
        private readonly UvfEntryInspector _inspector;
        private readonly UvfNodeResolver _resolver;
        private readonly ShortenedNameStore _longNames;
        private readonly UvfNodeMover _mover;
        private readonly UvfDirectoryReader _reader;
        private readonly UvfDirectoryRemover _remover;
        private readonly UvfLeftoverCleaner _leftovers;
        private readonly StorageLinks _links;
        private readonly ChangeLock _changes;

        public UvfStorageDecorator(
            IStorage underlyingStorage,
            VaultHandler vault,
            string? vaultBasePath = null,
            ILogger? logger = null)
            : base(underlyingStorage, vault, vaultBasePath ?? underlyingStorage.BaseFolderOrContainer)
        {
            if (_vault.IsCryptomatorV8())
            {
                throw new ArgumentException("VaultHandler must be configured for UVF format, not Cryptomator V8", nameof(vault));
            }

            _logger = logger;
            _shortening = vault.NameShortening;
            _changes = _structure.Changes;
            _inspector = new UvfEntryInspector(underlyingStorage, vault, _shortening);
            _resolver = new UvfNodeResolver(vault, _vaultBasePath, _shortening, _inspector);
            _longNames = new ShortenedNameStore(underlyingStorage, _shortening);
            _links = new StorageLinks(underlyingStorage, _vaultBasePath);
            _mover = new UvfNodeMover(underlyingStorage, _underlyingFiles);
            var conflicts = new SyncConflictResolver(_links, _resolver, _inspector, _longNames, _mover, _underlyingFiles, _changes);
            _reader = new UvfDirectoryReader(underlyingStorage, vault, _links, _shortening, _resolver, _longNames, conflicts, logger);
            _leftovers = new UvfLeftoverCleaner(underlyingStorage, _links, _shortening, _resolver, _inspector, _reader, logger);
            var planner = new UvfDeletionPlanner(underlyingStorage, _links, _resolver, _inspector, _reader, _leftovers);
            _remover = new UvfDirectoryRemover(underlyingStorage, _links, _resolver, _inspector, _reader, planner, _leftovers, _underlyingFiles, _structure);
        }

        private static bool IsRoot(string? virtualPath) => UvfPath.Split(virtualPath).Length == 0;

        /// <summary>What is stored under a path other than the root.</summary>
        private async Task<(UvfNode Node, UvfEntry Entry)> FindAsync(
            string virtualPath, CancellationToken cancellationToken, ICollection<string>? passed = null)
        {
            UvfNode node = await _resolver.ResolveAsync(virtualPath, cancellationToken, passed).ConfigureAwait(false);
            return (node, await _inspector.FindAsync(node, cancellationToken).ConfigureAwait(false));
        }

        /// <summary>
        /// Cleans up after a node that is no longer there. The operation itself has succeeded, and what stays behind
        /// is harmless, so an error is only logged.
        /// </summary>
        private async Task TidyUpAsync(Func<Task> operation)
        {
            try
            {
                await operation().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "A file that is no longer needed could not be deleted");
            }
        }

        private Task DeleteSidecarAsync(UvfNode node)
            => TidyUpAsync(() => _longNames.DeleteSidecarAsync(node, CancellationToken.None));
    }
}
