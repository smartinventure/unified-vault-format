using System.Runtime.ExceptionServices;
using UvfLib.Core.Api;

namespace UvfLib.Master.Common
{
    /// <summary>
    /// Stores one new version of a vault file without ever leaving the folder without a complete one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The new version is written to a file with a name of its own, flushed to the disk, read back, and then moved over
    /// the old one. Storages do that move in two steps: they delete the old file, then rename the new one. If the second
    /// step fails, the temporary file is the only copy of the seeds. So it is deleted only after the storage has just
    /// shown that there is a vault file. <see cref="VaultFileReader"/> finishes a move that a crash interrupted.
    /// </para>
    /// <para>
    /// Within the reach of <see cref="VaultFileLocks"/>, the old file can't change between the comparison and the move.
    /// Beyond it, storages can't compare and replace in one step, and a gap the length of one move remains: if two
    /// savers have both compared before either of them moves, the later move wins. The change of the other one is lost,
    /// for instance a removed user is back, although that saver was told that it succeeded. If it also added a seed, what
    /// it writes with that seed can't be read by anybody else, and not by itself after reopening.
    /// </para>
    /// </remarks>
    internal sealed class VaultFileReplacement(VaultFileStore store, string fileName, byte[] content)
    {
        private readonly string _temporaryName = VaultTemporaryFile.NewNameFor(fileName);

        /// <summary>Creates the file. An existing one is never replaced.</summary>
        /// <exception cref="IOException">The file exists, or the storage failed.</exception>
        public async Task CreateAsync(CancellationToken cancellationToken)
        {
            try
            {
                await WriteTemporaryFileAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                // Nothing has been encrypted with these seeds yet, so nothing can be lost.
                await store.TryDeleteAsync(_temporaryName).ConfigureAwait(false);
                throw;
            }

            using IDisposable entered = await store.LockAsync(CancellationToken.None).ConfigureAwait(false);
            await MoveIntoPlaceAsync(expected: null, overwrite: false).ConfigureAwait(false);
        }

        /// <summary>Replaces the file, or creates it.</summary>
        /// <param name="expected">The content the old file must have, or null if that doesn't matter.</param>
        /// <param name="cancellationToken">Has no effect any more once the move has begun.</param>
        /// <exception cref="VaultFileChangedException">The file has another content than expected.</exception>
        /// <exception cref="IOException">The storage failed. The message says if the new file has to be kept.</exception>
        public async Task ReplaceAsync(byte[]? expected, CancellationToken cancellationToken)
        {
            IDisposable entered;
            bool isWritten = false;
            try
            {
                await WriteTemporaryFileAsync(cancellationToken).ConfigureAwait(false);
                isWritten = true;
                entered = await store.LockAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                throw await GiveUpAsync(error, isWritten).ConfigureAwait(false);
            }

            using (entered)
            {
                bool isReplacing;
                try
                {
                    isReplacing = await IsThereAsExpectedAsync(expected, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception error)
                {
                    throw await GiveUpAsync(error, isWritten: true).ConfigureAwait(false);
                }

                await MoveIntoPlaceAsync(expected, overwrite: isReplacing).ConfigureAwait(false);
            }
        }

        private async Task WriteTemporaryFileAsync(CancellationToken cancellationToken)
        {
            await store.WriteAllBytesAsync(_temporaryName, content, cancellationToken).ConfigureAwait(false);
            byte[] written = await store.ReadAllBytesAsync(_temporaryName, cancellationToken).ConfigureAwait(false);
            if (!HasOwnContent(written))
            {
                throw new IOException($"The storage did not keep the new content of {fileName}.");
            }
        }

        private async Task<bool> IsThereAsExpectedAsync(byte[]? expected, CancellationToken cancellationToken)
        {
            byte[]? current = await store.TryReadAllBytesAsync(fileName, cancellationToken).ConfigureAwait(false);
            if (expected is null)
            {
                return current is not null;
            }

            if (current is null)
            {
                // Another saver may be in the middle of a move. Don't interfere.
                throw new IOException($"{fileName} is missing.");
            }

            return current.AsSpan().SequenceEqual(expected) ? true : throw new VaultFileChangedException();
        }

        // Before the move: deletes the temporary file if there is a vault file. Throws the error, or returns one that
        // names the temporary file if that is complete and has to be kept.
        private async Task<Exception> GiveUpAsync(Exception error, bool isWritten)
        {
            bool isVaultFileThere;
            try
            {
                isVaultFileThere = await store.TryReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false) is not null;
            }
            catch (Exception)
            {
                isVaultFileThere = false;
            }

            if (isVaultFileThere)
            {
                await store.TryDeleteAsync(_temporaryName).ConfigureAwait(false);
            }
            else if (isWritten)
            {
                return KeepTemporaryFile(error);
            }

            ExceptionDispatchInfo.Throw(error);
            throw error; // not reached
        }

        private async Task MoveIntoPlaceAsync(byte[]? expected, bool overwrite)
        {
            Exception? moveError = await TryMoveAsync(overwrite).ConfigureAwait(false);
            byte[]? current = await ReadBackAsync(moveError).ConfigureAwait(false);
            if (current is null)
            {
                // Only the old file was deleted. This move deletes nothing.
                Exception? secondError = await TryMoveAsync(overwrite: false).ConfigureAwait(false);
                moveError ??= secondError;
                current = await ReadBackAsync(moveError).ConfigureAwait(false) ?? throw KeepTemporaryFile(moveError);
            }

            if (moveError is not null)
            {
                await store.TryDeleteAsync(_temporaryName).ConfigureAwait(false); // there is a vault file, see above
            }

            if (HasOwnContent(current))
            {
                return; // even if an error was reported: only the reply got lost, or a reader finished the move
            }

            bool isExplained = !overwrite || expected is null || current.AsSpan().SequenceEqual(expected);
            if (moveError is not null && isExplained)
            {
                ExceptionDispatchInfo.Throw(moveError);
            }

            throw new VaultFileChangedException();
        }

        private async Task<Exception?> TryMoveAsync(bool overwrite)
        {
            try
            {
                await store.MoveAsync(_temporaryName, fileName, overwrite).ConfigureAwait(false);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private async Task<byte[]?> ReadBackAsync(Exception? moveError)
        {
            try
            {
                return await store.TryReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw KeepTemporaryFile(moveError ?? ex);
            }
        }

        private bool HasOwnContent(byte[] stored) => stored.AsSpan().SequenceEqual(content);

        private IOException KeepTemporaryFile(Exception? cause)
            => new(
                $"Saving {fileName} failed. Keep {_temporaryName}: if {fileName} is missing, it holds the vault file, " +
                "and opening the vault can put it in place.",
                cause);
    }
}
