using Microsoft.Extensions.Logging;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    public partial class UvfStorageDecorator
    {
        /// <summary>
        /// Creates a symlink. The target is stored in Normalization Form C, but otherwise not looked at: it can point
        /// anywhere and need not exist.
        /// </summary>
        /// <param name="symlinkPath">Where the symlink is created.</param>
        /// <param name="targetPath">What it points to.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="ArgumentException">A path is empty.</exception>
        /// <exception cref="IOException">The name is in use, or the storage failed.</exception>
        public async Task CreateSymlinkAsync(string symlinkPath, string targetPath, CancellationToken cancellationToken = default)
        {
            await CallerContext.LeaveAsync();
            ArgumentException.ThrowIfNullOrEmpty(symlinkPath);
            ArgumentException.ThrowIfNullOrEmpty(targetPath);
            try
            {
                byte[] content = _vault.EncryptSymlinkTarget(targetPath);
                using IDisposable entered = await _changes.EnterAsync(cancellationToken).ConfigureAwait(false);
                var passed = new HashSet<string>(StringComparer.Ordinal);
                (UvfNode node, UvfEntry existing) = await FindAsync(symlinkPath, cancellationToken, passed).ConfigureAwait(false);
                await PrepareFolderAsync(node, existing, passed, cancellationToken).ConfigureAwait(false);

                await _longNames.WriteSidecarAsync(node, cancellationToken).ConfigureAwait(false);
                await _underlyingStorage.CreateDirectoryAsync(node.StoredPath, cancellationToken).ConfigureAwait(false);
                await WriteNewAsync(node.StoredPath, UvfFolderFiles.Symlink, content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogError(ex, "Error creating UVF symlink");
                throw new IOException($"Failed to create symlink '{symlinkPath}' -> '{targetPath}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Reads what a symlink points to, exactly as it is stored. Whoever wrote the vault chose the text: check it, e.g.
        /// with <see cref="PointsOutsideVault"/>, before following it.
        /// </summary>
        /// <param name="symlinkPath">The symlink.</param>
        /// <param name="cancellationToken">Cancels the calls to the storage.</param>
        /// <exception cref="FileNotFoundException">There is no such symlink.</exception>
        /// <exception cref="IOException">The symlink cannot be decrypted, or the storage failed.</exception>
        public async Task<string> ReadSymlinkAsync(string symlinkPath, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(symlinkPath);
            try
            {
                if (!await IsSymlinkAsync(symlinkPath, cancellationToken).ConfigureAwait(false))
                {
                    throw new FileNotFoundException($"Symlink not found: {symlinkPath}");
                }

                UvfNode node = await _resolver.ResolveAsync(symlinkPath, cancellationToken).ConfigureAwait(false);
                string file = StoragePaths.Combine(node.StoredPath, UvfFolderFiles.Symlink);
                FileObject info = await _underlyingStorage.GetFileInfoAsync(file, cancellationToken).ConfigureAwait(false);
                if (info.Size > UvfFolderFiles.MaxSize)
                {
                    throw new IOException("The file is too large for a symlink.");
                }

                return _vault.DecryptSymlinkTarget(
                    await StorageFileContent.ReadAsync(_underlyingStorage, file, info.Size, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not (FileNotFoundException or OperationCanceledException))
            {
                _logger?.LogError(ex, "Error reading UVF symlink");
                throw new IOException($"Failed to read symlink '{symlinkPath}': {ex.Message}", ex);
            }
        }

        /// <summary>Whether there is a symlink at the path.</summary>
        /// <exception cref="IOException">The storage failed, so it is unknown.</exception>
        public Task<bool> IsSymlinkAsync(string path, CancellationToken cancellationToken = default)
            => IsKnownAsync(path, UvfEntryKind.Symlink, cancellationToken);

        /// <summary>
        /// Whether the target of a symlink leads out of the vault, judged by the text alone. Absolute targets and targets
        /// with a drive letter always count as outside, and a backslash counts as a separator if that leads out. Other
        /// symlinks on the way are not followed, so "false" does not replace a check of each step.
        /// </summary>
        /// <param name="linkPath">The path of the symlink in the vault.</param>
        /// <param name="target">Its target, see <see cref="ReadSymlinkAsync"/>.</param>
        public static bool PointsOutsideVault(string linkPath, string target)
        {
            ArgumentNullException.ThrowIfNull(target);
            bool isAbsolute = target.StartsWith('/') || target.StartsWith('\\')
                || (target.Length > 1 && target[1] == ':' && char.IsAsciiLetter(target[0]));
            int depth = Math.Max(0, UvfPath.Split(linkPath).Length - 1);
            return isAbsolute || LeavesRoot(depth, target.Split('/')) || LeavesRoot(depth, target.Split('/', '\\'));
        }

        private static bool LeavesRoot(int depth, string[] steps)
        {
            foreach (string step in steps)
            {
                depth += step switch
                {
                    "" or "." => 0,
                    ".." => -1,
                    _ => 1,
                };
                if (depth < 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
