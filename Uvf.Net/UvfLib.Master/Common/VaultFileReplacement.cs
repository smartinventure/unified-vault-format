using System.Runtime.ExceptionServices;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;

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
    /// shown that there is a vault file, and not a damaged one. <see cref="VaultFileReader"/> finishes a move that a crash interrupted.
    /// </para>
    /// <para>
    /// Within the reach of <see cref="VaultFileLocks"/>, the old file can't change between the comparison and the move.
    /// Beyond it, storages can't compare and replace in one step, and a gap the length of one move remains: if two
    /// savers have both compared before either of them moves, the later move wins. The change of the other one is lost,
    /// for instance a removed user is back, although that saver was told that it succeeded. If it also added a seed, what
    /// it writes with that seed can't be read by anybody else, and not by itself after reopening. Creating has the same
    /// gap: a move that must not overwrite is a check and then a rename on Linux, so of two vaults that are created in
    /// one folder at the same moment, the first can be lost although its creation was reported as successful.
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

        /// <summary>Replaces the file.</summary>
        /// <param name="expected">The content the old file must have.</param>
        /// <param name="cancellationToken">Has no effect any more once the move has begun.</param>
        /// <exception cref="VaultFileChangedException">The file has another content than expected.</exception>
        /// <exception cref="IOException">The storage failed. The message says if the new file has to be kept.</exception>
        public Task ReplaceAsync(byte[] expected, CancellationToken cancellationToken)
            => ReplaceAsync(expected, () => EnsureThereAsExpectedAsync(expected, cancellationToken), cancellationToken);

        /// <summary>
        /// Replaces or creates the file, after which no earlier version counts any more. Once the new version is on the disk
        /// and the old file is found unchanged, a backup of the old file is written and the files of interrupted saves are
        /// renamed, all before the move: whenever this is interrupted, either the old file is there, or the new version is
        /// the only one that a reader can put in place. If the old file has changed, nothing stays behind.
        /// </summary>
        /// <param name="previous">The content the old file must have, or null if it must be missing.</param>
        /// <exception cref="VaultFileChangedException">The file has another content.</exception>
        /// <exception cref="IOException">The storage failed. The message says if the new file has to be kept.</exception>
        public Task RecoverAsync(byte[]? previous)
            => ReplaceAsync(previous, () => PrepareRecoveryAsync(previous), CancellationToken.None);

        // An expected content of null means that the file must be missing. The preparation runs right before the move.
        private async Task ReplaceAsync(byte[]? expected, Func<Task> prepareMove, CancellationToken cancellationToken)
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
                throw await GiveUpAsync(error, expected, isWritten).ConfigureAwait(false);
            }

            using (entered)
            {
                try
                {
                    await prepareMove().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (Exception error)
                {
                    throw await GiveUpAsync(error, expected, isWritten: true).ConfigureAwait(false);
                }

                await MoveIntoPlaceAsync(expected, overwrite: expected is not null).ConfigureAwait(false);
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

        private async Task EnsureThereAsExpectedAsync(byte[] expected, CancellationToken cancellationToken)
        {
            byte[]? current = await store.TryReadAllBytesAsync(fileName, cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                // Another saver may be in the middle of a move. Don't interfere.
                throw new IOException($"{fileName} is missing.");
            }

            if (!current.AsSpan().SequenceEqual(expected))
            {
                throw new VaultFileChangedException();
            }
        }

        private async Task PrepareRecoveryAsync(byte[]? previous)
        {
            byte[]? current = await store.TryReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false);
            bool isUnchanged = previous is null ? current is null : current is not null && current.AsSpan().SequenceEqual(previous);
            if (!isUnchanged)
            {
                throw new VaultFileChangedException();
            }

            if (previous is not null)
            {
                await store.CreateBackupAsync(fileName, previous).ConfigureAwait(false);
            }

            await store.SetAsideTemporaryFilesAsync(fileName, except: _temporaryName).ConfigureAwait(false);
        }

        // Before the move: deletes the temporary file if there is an undamaged vault file. Throws the error, or returns one
        // that names the temporary file if that is complete and has to be kept.
        private async Task<Exception> GiveUpAsync(Exception error, byte[]? expected, bool isWritten)
        {
            byte[]? current;
            try
            {
                current = await store.TryReadAllBytesAsync(fileName, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                current = null;
            }

            if (current is not null && IsUndamaged(current, expected))
            {
                await store.TryDeleteAsync(_temporaryName).ConfigureAwait(false);
            }
            else if (isWritten)
            {
                // It was not compared with the stored file, or differs from it.
                return new IOException(
                    $"Saving {fileName} failed, and {fileName} is missing, damaged or can't be read. Keep {_temporaryName}, " +
                    $"which has the change, but don't just rename it if {fileName} is there again: it may be based on an outdated version.",
                    error);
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

            if (!IsUndamaged(current, expected))
            {
                throw new IOException(
                    $"Saving {fileName} failed, and {fileName} is damaged now. Keep {_temporaryName}, which holds the new vault file: " +
                    $"the administrator can replace {fileName} with it, unless another change has been saved since.",
                    moveError);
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

        private bool IsUndamaged(byte[] stored, byte[]? expected)
            => HasOwnContent(stored)
                || (expected is not null && stored.AsSpan().SequenceEqual(expected))
                || UvfVaultFile.HasValidForm(stored);

        // After the move has begun, so the stored file was compared before.
        private IOException KeepTemporaryFile(Exception? cause)
            => new(
                $"Saving {fileName} failed. Keep {_temporaryName}: if {fileName} is missing, it holds the vault file, " +
                "and opening the vault can put it in place.",
                cause);
    }
}
