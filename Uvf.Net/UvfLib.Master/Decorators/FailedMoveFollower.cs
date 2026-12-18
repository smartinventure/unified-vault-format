using System.Runtime.InteropServices;
using StorageLib.Abstractions;
using UvfLib.Core.Uvf;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Finds out where the open files are after a move or a deletion that failed, as it may have taken effect all the same.
    /// </summary>
    /// <remarks>
    /// All of this runs while another error is reported, or is of use only then. So it throws nothing and ignores that the
    /// caller may have cancelled.
    /// </remarks>
    internal sealed class FailedMoveFollower(IStorage storage, OpenFileRegistry openFiles)
    {
        /// <summary>
        /// Remembers the header of the file at the destination if it is open, so that it can be recognized after the move has
        /// failed. Null if it is not open or could not be read, or if the source is a copy of it. An open file that was only
        /// created may have no header yet: then it is recognized by that, but only on a local disk. Elsewhere, a copy of the
        /// source that was interrupted can look the same.
        /// </summary>
        public async Task<ReplacedFile?> LookAtAsync(string source, string destination)
        {
            bool isOpen = openFiles.FilesAtOrBelow(destination).Any(file => file.Content.HasHandles);
            if (!isOpen || await TryReadHeaderAsync(destination).ConfigureAwait(false) is not byte[] ownHeader)
            {
                return null;
            }

            byte[]? newHeader = await TryReadHeaderAsync(source).ConfigureAwait(false);
            bool isLikeSource = newHeader is not null && newHeader.AsSpan().SequenceEqual(ownHeader);
            if (ownHeader.Length == BlockLayout.FileHeaderSize)
            {
                return isLikeSource ? null : new ReplacedFile(ownHeader, IsLikeSource: false);
            }

            return storage.Type == EnumStorageType.Local && newHeader is not null ? new ReplacedFile(ownHeader, isLikeSource) : null;
        }

        /// <summary>
        /// A move that failed may still have moved the file, or only deleted the one it was to replace. Where that stays
        /// unclear, the open file is detached: its handles keep its length, but never share it with another file. It is not
        /// known to be gone, so its handles keep writing.
        /// </summary>
        /// <param name="source">What was to be moved.</param>
        /// <param name="destination">Where to.</param>
        /// <param name="replaced">What an open destination looked like, see <see cref="LookAtAsync"/>.</param>
        /// <param name="overwrite">
        /// Whether the move could replace the destination. If not, the destination is as it was: it may have come into
        /// being just before the move, which is why the move failed.
        /// </param>
        public async Task FollowAsync(string source, string destination, ReplacedFile? replaced, bool overwrite)
        {
            IReadOnlyList<string> sources = openFiles.PathsAtOrBelow(source);
            IEnumerable<string> destinations = overwrite ? openFiles.PathsAtOrBelow(destination).Except(sources) : [];
            foreach (string path in destinations)
            {
                // A file that is there can be the old one or a copy of the source, which only the header tells.
                if (replaced == null || !await IsStillThereAsync(path, replaced, source).ConfigureAwait(false))
                {
                    openFiles.Detach(path, isGone: false);
                }
            }

            foreach (string path in sources)
            {
                bool? isStillThere = await ExistsAsync(path).ConfigureAwait(false);
                if (isStillThere == true)
                {
                    continue;
                }

                string newPath = destination + path[source.Length..];
                bool isAnotherFileThere = openFiles.PathsAtOrBelow(newPath).Count > 0;
                if (isStillThere == false && !isAnotherFileThere && await ExistsAsync(newPath).ConfigureAwait(false) == true)
                {
                    openFiles.Move(path, newPath);
                }
                else
                {
                    openFiles.Detach(path, isGone: false);
                }
            }
        }

        /// <summary>
        /// A delete that failed may still have deleted the file, or some files of a folder. A file the storage says is gone
        /// is known to be gone; one whose existence it does not tell stays open for writing, as it may still be there.
        /// </summary>
        public async Task DetachMissingAsync(string path)
        {
            foreach (string openPath in openFiles.PathsAtOrBelow(path))
            {
                bool? exists = await ExistsAsync(openPath).ConfigureAwait(false);
                if (exists != true)
                {
                    openFiles.Detach(openPath, isGone: exists == false);
                }
            }
        }

        /// <summary>Whether there is a file, or null if the storage does not tell.</summary>
        private async Task<bool?> ExistsAsync(string path)
        {
            try
            {
                return await storage.FileExistsAsync(path, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether the file is the one from before the move. If the source looked the same, it is if the source was not moved.
        /// </summary>
        private async Task<bool> IsStillThereAsync(string path, ReplacedFile replaced, string source) =>
            await TryReadHeaderAsync(path).ConfigureAwait(false) is byte[] found
            && found.AsSpan().SequenceEqual(replaced.OwnHeader)
            && (!replaced.IsLikeSource || await ExistsAsync(source).ConfigureAwait(false) == true);

        /// <summary>The header, or what there is of it, or null if the file can't be read.</summary>
        private async Task<byte[]?> TryReadHeaderAsync(string path)
        {
            byte[] header = new byte[BlockLayout.FileHeaderSize];
            GCHandle pin = GCHandle.Alloc(header, GCHandleType.Pinned);
            try
            {
                IntPtr handle = await storage.OpenAsync(path, OpenFlags.ReadOnly, CancellationToken.None).ConfigureAwait(false);
                try
                {
                    int count = await storage.ReadAsync(path, handle, 0, header.Length, pin.AddrOfPinnedObject(), CancellationToken.None).ConfigureAwait(false);
                    return header[..count];
                }
                finally
                {
                    await storage.CloseAsync(path, handle, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                pin.Free();
            }
        }
    }
}
