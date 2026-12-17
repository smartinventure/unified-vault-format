using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// A file that was opened on the storage below a vault: the storage's handle, a stream over it for the crypto streams,
    /// and the share in what all handles of the file have in common.
    /// </summary>
    /// <param name="file">The storage's handle.</param>
    /// <param name="stream">The stream over the handle.</param>
    /// <param name="reference">The share in the content, a private one where every handle has a copy of its own.</param>
    /// <param name="presence">The share in the file at the path, which tells whether it was moved, deleted or replaced.</param>
    /// <param name="rules">What the storage's handle may still do once its file is no longer at its path.</param>
    internal sealed class OpenedFile(
        UnderlyingFile file, Stream stream, OpenFileReference reference, OpenFileReference presence, DetachedHandleRules rules)
    {
        public string Path => file.Path;

        public IntPtr Handle => file.Handle;

        public Stream Stream => stream;

        public OpenFileState State => reference.File;

        /// <summary>The file is known to have been deleted or replaced while the handle was open.</summary>
        public bool IsGone => presence.File.IsGone;

        /// <summary>
        /// The file was deleted or replaced, and the storage may write by the path the handle was opened with, which may lead
        /// to another file now: nothing is written any more, see <see cref="DetachedHandleRules"/>.
        /// </summary>
        public bool RefusesWrites => rules.RefusesWritesWhenGone && IsGone;

        /// <summary>The path the handle was opened with no longer leads to its file.</summary>
        private bool IsAway => presence.File.IsDetached || OpenFileRegistry.KeyOf(presence.File.Path) != OpenFileRegistry.KeyOf(file.Path);

        /// <summary>
        /// Closes the storage's handle. The streams on top must have written everything before. A handle that would copy its
        /// content to another file at its old path is left open instead, see <see cref="DetachedHandleRules"/>.
        /// </summary>
        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            CallerContext.Hide();
            try
            {
                if (file.Handle == IntPtr.Zero)
                {
                    return;
                }

                if (rules.ClosingWritesByPath && IsAway)
                {
                    await rules.CloseAwayAsync(file, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await file.Storage.CloseAsync(file.Path, file.Handle, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                Leave(); // only now, as the storage may report what was written only when the handle is closed
            }
        }

        /// <summary>Gives up the share, for a handle that the storage closes itself.</summary>
        public void Leave()
        {
            reference.Dispose();
            presence.Dispose();
        }

        /// <summary>The crypto streams are ready. From now on a writer does not ask the storage for the length any more.</summary>
        public void CompleteOpening() => reference.CompleteOpening();
    }
}
