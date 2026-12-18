using StorageLib.Abstractions;
using UvfLib.Master.Common;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Moves a node in the storage. Only file operations are used, which every connector supports, including those that
    /// cannot move directories.
    /// </summary>
    internal sealed class UvfNodeMover(IStorage storage, UnderlyingFiles files)
    {
        public Task MoveFileAsync(string source, string target, bool overwrite, CancellationToken cancellationToken)
            => files.MoveAsync(source, target, overwrite, cancellationToken);

        /// <summary>
        /// Moves the files of a directory's or symlink's folder into another one, which is created if necessary. The
        /// dir.uvf or symlink.uvf comes last: with it, the entry changes its place. Temporary files stay behind with the
        /// source folder, which the caller deletes.
        /// </summary>
        public async Task MoveFolderAsync(string source, string target, bool overwrite, CancellationToken cancellationToken)
        {
            var found = await storage.ReadDirAsync(source, readOnly: true, cancellationToken).ConfigureAwait(false);
            string[] names = found.Where(item => !item.IsDirectory && !UvfFolderFiles.IsTemporary(item.Filename))
                .Select(item => item.Filename)
                .OrderBy(name => name is UvfFolderFiles.Directory or UvfFolderFiles.Symlink)
                .ToArray();

            await storage.CreateDirectoryAsync(target, cancellationToken).ConfigureAwait(false);
            foreach (string name in names)
            {
                await storage.MoveAsync(StoragePaths.Combine(source, name), StoragePaths.Combine(target, name), overwrite, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
