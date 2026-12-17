using StorageLib.Abstractions;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// A file that was opened on the storage below a vault: the storage's handle, a stream over it for the crypto streams,
    /// and the share in what all handles of the file have in common.
    /// </summary>
    /// <param name="file">The storage's handle.</param>
    /// <param name="stream">The stream over the handle.</param>
    /// <param name="reference">The share in the file, a private one where every handle has a copy of its own.</param>
    /// <param name="refusesWritesWhenGone">See <see cref="DetachedHandleRules"/>.</param>
    internal sealed class OpenedFile(UnderlyingFile file, Stream stream, OpenFileReference reference, bool refusesWritesWhenGone)
    {
        public string Path => file.Path;

        public IntPtr Handle => file.Handle;

        public Stream Stream => stream;

        public OpenFileState State => reference.File;

        /// <summary>The file is known to have been deleted or replaced while the handle was open.</summary>
        public bool IsGone => reference.File.IsGone;

        /// <summary>
        /// The file is known to be gone, and the storage may write by the path the handle was opened with, which may lead
        /// to another file now: nothing is written any more, see <see cref="DetachedHandleRules"/>.
        /// </summary>
        public bool RefusesWrites => refusesWritesWhenGone && IsGone;

        /// <summary>Closes the storage's handle. The streams on top must have written everything before.</summary>
        public async Task CloseAsync(CancellationToken cancellationToken)
        {
            CallerContext.Hide();
            try
            {
                if (file.Handle != IntPtr.Zero)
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
        public void Leave() => reference.Dispose();

        /// <summary>The crypto streams are ready. From now on a writer does not ask the storage for the length any more.</summary>
        public void CompleteOpening() => reference.CompleteOpening();
    }
}
