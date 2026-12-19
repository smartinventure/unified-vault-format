using UvfLib.Core.Api;
using UvfLib.Vault;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// One handle of a file in a vault. Takes the locks that every call needs: first the handle's own one, as its streams
    /// share one position, then the turn of the file or a registered read. See <see cref="OpenFileState"/>.
    /// </summary>
    internal sealed class VaultFileAccess
    {
        private readonly OpenedFile _file;
        private readonly VaultFileStreams _streams;
        private readonly SharedContent _content;
        private readonly FileTurns _turns;
        private readonly TurnLock _calls;
        private readonly int _blockSize;

        public VaultFileAccess(VaultHandler vault, OpenedFile file, StorageCallGuard guard)
        {
            _file = file;
            _streams = new VaultFileStreams(vault, file);
            _content = file.State.Content;
            _turns = file.State.Turns;
            _calls = new TurnLock(guard);
            _blockSize = vault.ContentLayout.CleartextSize;
        }

        public OpenedFile File => _file;

        public bool IsClosed => _streams.IsClosed;

        /// <summary>Whether closing the handle would have to wait now.</summary>
        public bool IsBusy => _calls.IsTaken || _turns.IsTaken;

        /// <summary>Gets the handle ready while it is opened. The caller has the turn of the file.</summary>
        /// <exception cref="DamagedFileException">The header of the file is damaged.</exception>
        public void CompleteOpening(VaultFileUse use, bool isNewFile, CancellationToken cancellationToken)
        {
            try
            {
                if (isNewFile)
                {
                    _streams.CompleteNewFile(cancellationToken);
                }

                _streams.Prepare(use, cancellationToken);
            }
            catch (Exception ex) when (DamagedFile.IsDamage(ex))
            {
                throw DamagedFile.From(ex);
            }

            _file.CompleteOpening();
        }

        /// <summary>Closes the streams of a handle that could not be opened. Writes nothing. The caller has the turn of the file.</summary>
        public void CancelOpening() => _streams.Discard();

        /// <summary>Reads on the thread of the caller. Like <see cref="Write"/> without any allocation, as small calls are many.</summary>
        /// <exception cref="DamagedFileException">A block of the file is damaged.</exception>
        public int Read(long offset, Span<byte> destination)
        {
            BlockRange range = BlockRange.OfBytes(offset, destination.Length, _blockSize);
            EnterCall();
            try
            {
                return _streams.TryReadHeldBlock(offset, destination, range)
                    ?? TryRead(offset, destination, range)
                    ?? PrepareAndRead(offset, destination, range);
            }
            catch (Exception ex) when (DamagedFile.IsDamage(ex))
            {
                throw DamagedFile.From(ex);
            }
            finally
            {
                _calls.Exit();
            }
        }

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
        {
            var call = CallMode.Async(cancellationToken);
            BlockRange range = BlockRange.OfBytes(offset, destination.Length, _blockSize);
            await EnterCallAsync(call).ConfigureAwait(false);
            try
            {
                int? count = _streams.TryReadHeldBlock(offset, destination.Span, range);
                if (count != null)
                {
                    return count.Value;
                }

                await _turns.EnterReadAsync(range, cancellationToken).ConfigureAwait(false);
                try
                {
                    count = await Task.Run(() => _streams.TryRead(offset, destination.Span, range)).ConfigureAwait(false);
                }
                finally
                {
                    _turns.ExitRead(range);
                }

                return count ?? await PrepareAndReadAsync(offset, destination, range, call).ConfigureAwait(false);
            }
            catch (Exception ex) when (DamagedFile.IsDamage(ex))
            {
                throw DamagedFile.From(ex);
            }
            finally
            {
                _calls.Exit();
            }
        }

        /// <param name="offset">Where to write, or null for the end of the file.</param>
        /// <param name="data">The cleartext.</param>
        public void Write(long? offset, ReadOnlySpan<byte> data)
        {
            EnterCall();
            try
            {
                EnsureWritable();
                _turns.Enter();
                try
                {
                    _streams.Write(offset, data, CancellationToken.None);
                }
                finally
                {
                    _turns.Exit();
                }
            }
            catch (Exception ex) when (DamagedFile.IsDamage(ex))
            {
                throw DamagedFile.From(ex);
            }
            finally
            {
                _calls.Exit();
            }
        }

        /// <param name="offset">Where to write, or null for the end of the file.</param>
        /// <param name="data">The cleartext.</param>
        /// <param name="cancellationToken">Ends the waiting; then nothing was written.</param>
        public ValueTask WriteAsync(long? offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            ChangeAsync(
                () =>
                {
                    EnsureWritable();
                    _streams.Write(offset, data.Span, cancellationToken);
                },
                CallMode.Async(cancellationToken));

        public ValueTask SetLengthAsync(long length, CallMode call) =>
            ChangeAsync(
                () =>
                {
                    EnsureWritable();
                    _streams.SetLength(length, call.Token);
                },
                call);

        /// <summary>Like <see cref="SetLengthAsync"/>, but never shortens the file, also if another handle extends it meanwhile.</summary>
        public ValueTask ExtendAsync(long length, CallMode call) =>
            ChangeAsync(
                () =>
                {
                    EnsureWritable();
                    _streams.Extend(length, call.Token);
                },
                call);

        /// <summary>Writes the content that is still in memory to the storage's handle. Later writes keep working.</summary>
        public ValueTask FlushAsync(CallMode call) =>
            ChangeAsync(
                () =>
                {
                    EnsureWritable();
                    _streams.Flush(call.Token);
                },
                call);

        /// <summary>The cleartext length, with what other handles have written.</summary>
        public async ValueTask<long> GetLengthAsync(CallMode call)
        {
            if (_content.Length is long known)
            {
                return known;
            }

            await ChangeAsync(() => _streams.PrepareReading(call.Token), call).ConfigureAwait(false);
            return _content.Length ?? 0;
        }

        /// <summary>
        /// Writes what the streams still hold and closes them, but not the storage's handle. Returns false if that was done
        /// before. The streams are closed even if writing fails.
        /// </summary>
        /// <exception cref="OperationCanceledException">The handle is still open and usable.</exception>
        public async ValueTask<bool> CloseAsync(CallMode call)
        {
            await _calls.EnterAsync(call).ConfigureAwait(false);
            try
            {
                if (_streams.IsClosed)
                {
                    return false;
                }

                await _turns.EnterAsync(call).ConfigureAwait(false);
                try
                {
                    await call.RunAsync(() => CloseStreams(call.Token)).ConfigureAwait(false);
                    return true;
                }
                finally
                {
                    _turns.Exit();
                }
            }
            finally
            {
                _calls.Exit();
            }
        }

        /// <summary>
        /// A handle whose file is gone gives up what it holds instead of writing it, see <see cref="DetachedHandleRules"/>. If
        /// that is anything it was told it wrote, the loss is reported, never silent.
        /// </summary>
        /// <exception cref="IOException">Writes the handle had accepted are given up.</exception>
        private void CloseStreams(CancellationToken cancellationToken)
        {
            if (!_file.RefusesWrites)
            {
                _streams.Close(cancellationToken);
                return;
            }

            bool heldWrites = _streams.HoldsUnsavedWrites;
            _streams.Discard();
            if (heldWrites)
            {
                throw new IOException(
                    "The file was deleted or replaced while it was open; what the handle had not written yet is lost with it.");
            }
        }

        /// <summary>Fails for a handle whose file is gone where the storage may write by path, see <see cref="DetachedHandleRules"/>.</summary>
        private void EnsureWritable()
        {
            if (_file.RefusesWrites)
            {
                throw new IOException(StorageHandleStream.GoneMessage);
            }
        }

        private int? TryRead(long offset, Span<byte> destination, BlockRange range)
        {
            _turns.EnterRead(range);
            try
            {
                return _streams.TryRead(offset, destination, range);
            }
            finally
            {
                _turns.ExitRead(range);
            }
        }

        private int PrepareAndRead(long offset, Span<byte> destination, BlockRange range)
        {
            _turns.Enter();
            try
            {
                if (PrepareReading(offset, destination, CancellationToken.None) is int count)
                {
                    return count;
                }

                _turns.EnterRead(range); // does not wait, see PrepareAndReadAsync
            }
            finally
            {
                _turns.Exit();
            }

            try
            {
                return _streams.ReadPrepared(offset, destination);
            }
            finally
            {
                _turns.ExitRead(range);
            }
        }

        private async ValueTask<int> PrepareAndReadAsync(long offset, Memory<byte> destination, BlockRange range, CallMode call)
        {
            await _turns.EnterAsync(call).ConfigureAwait(false);
            try
            {
                int? count = await call.RunAsync(() => PrepareReading(offset, destination.Span, call.Token)).ConfigureAwait(false);
                if (count != null)
                {
                    return count.Value;
                }

                // Does not wait: only who has the turn closes blocks. From here on others can write to other blocks.
                await _turns.EnterReadAsync(range, call.Token).ConfigureAwait(false);
            }
            finally
            {
                _turns.Exit();
            }

            try
            {
                return await call.RunAsync(() => _streams.ReadPrepared(offset, destination.Span)).ConfigureAwait(false);
            }
            finally
            {
                _turns.ExitRead(range);
            }
        }

        private int? PrepareReading(long offset, Span<byte> destination, CancellationToken cancellationToken)
        {
            _streams.PrepareReading(cancellationToken);
            return _streams.HasUnsavedBlocks ? _streams.ReadWithUnsavedBlocks(offset, destination, cancellationToken) : null;
        }

        private async ValueTask ChangeAsync(Action change, CallMode call)
        {
            await EnterCallAsync(call).ConfigureAwait(false);
            try
            {
                await _turns.EnterAsync(call).ConfigureAwait(false);
                try
                {
                    await call.RunAsync(change).ConfigureAwait(false);
                }
                catch (Exception ex) when (DamagedFile.IsDamage(ex))
                {
                    throw DamagedFile.From(ex);
                }
                finally
                {
                    _turns.Exit();
                }
            }
            finally
            {
                _calls.Exit();
            }
        }

        private void EnterCall()
        {
            _calls.Enter();
            EnsureOpen();
        }

        private async ValueTask EnterCallAsync(CallMode call)
        {
            await _calls.EnterAsync(call).ConfigureAwait(false);
            EnsureOpen();
        }

        /// <summary>The call has begun, so it ends here if the handle is closed.</summary>
        private void EnsureOpen()
        {
            if (_streams.IsClosed)
            {
                _calls.Exit();
                throw new ObjectDisposedException(nameof(VaultFileAccess), "The file is closed.");
            }
        }
    }
}
