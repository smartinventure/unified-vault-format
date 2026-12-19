using UvfLib.Vault;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// What one handle does with a file, and how that fits to the other handles: it has their unsaved content saved first,
    /// takes over what they changed, keeps readers out of the blocks it changes, and tells the others.
    /// </summary>
    /// <remarks>
    /// The streams do not lock anything. Everything here needs the turn of the file, except where it says that it needs a
    /// registered read. <see cref="VaultFileAccess"/> takes care of that and lets one call of the handle run at a time.
    /// </remarks>
    internal sealed class VaultFileStreams
    {
        private readonly VaultHandler _vault;
        private readonly Stream _file;
        private readonly FileTurns _turns;
        private readonly SharedContent _content;
        private readonly CryptoStreams _streams;

        public VaultFileStreams(VaultHandler vault, OpenedFile file)
        {
            _vault = vault;
            _file = file.Stream;
            _turns = file.State.Turns;
            _content = file.State.Content;
            _streams = new CryptoStreams(vault, file);
        }

        public bool IsClosed { get; private set; }

        /// <summary>Gets the streams ready for what the file is opened for.</summary>
        public void Prepare(VaultFileUse use, CancellationToken cancellationToken)
        {
            switch (use)
            {
                case VaultFileUse.Read:
                    PrepareReading(cancellationToken);
                    break;
                case VaultFileUse.WriteSequential:
                    _streams.OpenWriter(startsAtBeginning: true, cancellationToken);
                    break;
                case VaultFileUse.WriteRandom:
                    TrySaveOthers(cancellationToken);
                    _streams.OpenWriter(startsAtBeginning: false, cancellationToken);
                    break;
            }
        }

        /// <summary>
        /// Makes a file that was just created a valid empty UVF file, as the handle may be closed without any write. Keeps no
        /// stream: another handle may write the file before this one does.
        /// </summary>
        public void CompleteNewFile(CancellationToken cancellationToken)
        {
            if (!_vault.ContentLayout.HasEofBlock || _file.Length != 0)
            {
                return;
            }

            _turns.Close(BlockRange.All, cancellationToken);
            _vault.WriteEmptyUvfFile(_file);
            _content.Replace();
            _turns.Reopen();
        }

        /// <summary>
        /// Reads from the block that the handle has in memory. Needs neither the turn nor a registered read, as nobody else
        /// touches that buffer. While another handle is writing to the block, this is a read that came before that write.
        /// Returns null if the block is not there or has changed.
        /// </summary>
        public int? TryReadHeldBlock(long offset, Span<byte> destination, BlockRange range) =>
            _streams.Holds(range) && _content.IsCurrent(_streams.View) ? _streams.Read(offset, destination) : null;

        /// <summary>
        /// Reads while these blocks are registered for reading. Returns null if the handle needs the turn first, for
        /// <see cref="PrepareReading"/>.
        /// </summary>
        public int? TryRead(long offset, Span<byte> destination, BlockRange range)
        {
            if (!_streams.CanRead)
            {
                return null;
            }

            if (!_content.IsCurrent(_streams.View))
            {
                if (!_content.TryTakeNews(_streams.View, range, out ContentNews news))
                {
                    return null;
                }

                _streams.Apply(news);
            }

            return _streams.Read(offset, destination);
        }

        /// <summary>Saves what others have, as far as possible, and opens a stream that can read.</summary>
        public void PrepareReading(CancellationToken cancellationToken)
        {
            bool isSaved = TrySaveOthers(cancellationToken);
            TakeOverNews();
            _streams.OpenReader(cancellationToken);
            if (!isSaved)
            {
                _streams.ShowOnlyStoredContent();
            }
        }

        /// <summary>
        /// Reads what <see cref="PrepareReading"/> has prepared: with the turn if the handle has unsaved content, else with a
        /// registered read.
        /// </summary>
        public int ReadPrepared(long offset, Span<byte> destination) => _streams.Read(offset, destination);

        public bool HasUnsavedBlocks => _streams.Writer is { UnsavedBlocks.IsEmpty: false };

        /// <summary>Whether closing would write something this handle was asked to write: blocks, or zeros it extended by.</summary>
        public bool HoldsUnsavedWrites => _streams.Writer is { UnsavedBlocks.IsEmpty: false } or { OwnsExtension: true };

        /// <summary>Reads while the handle has unsaved content. Loading a chunk may push others out of the cache.</summary>
        public int ReadWithUnsavedBlocks(long offset, Span<byte> destination, CancellationToken cancellationToken)
        {
            ISharedFileWriter writer = _streams.Writer!;
            BlockRange range = writer.UnsavedBlocks;
            _turns.Close(range, cancellationToken);
            try
            {
                return ReadPrepared(offset, destination);
            }
            finally
            {
                _streams.Publish(range, writer);
            }
        }

        /// <param name="offset">Where to write, or null for the end of the file.</param>
        /// <param name="data">The cleartext.</param>
        /// <param name="cancellationToken">Ends the waiting for readers; then nothing was written.</param>
        public void Write(long? offset, ReadOnlySpan<byte> data, CancellationToken cancellationToken)
        {
            SaveOthers(cancellationToken);
            TakeOverNews();
            ISharedFileWriter writer = _streams.WriterFor(offset, cancellationToken);
            long position = offset ?? writer.Length;
            BlockRange range = writer.BlocksTouchedByWrite(position, data.Length);
            _turns.Close(range, cancellationToken);
            try
            {
                if (writer is RandomWriteEncryptingStream random)
                {
                    random.Position = position;
                }

                ((Stream)writer).Write(data);
            }
            finally
            {
                _streams.Publish(range, writer);
            }
        }

        public void SetLength(long length, CancellationToken cancellationToken)
        {
            SaveOthers(cancellationToken);
            TakeOverNews();
            SetLength(_streams.OpenRandomWriter(cancellationToken), length, cancellationToken);
        }

        /// <summary>Makes the file at least this long.</summary>
        public void Extend(long length, CancellationToken cancellationToken)
        {
            SaveOthers(cancellationToken);
            TakeOverNews();
            RandomWriteEncryptingStream writer = _streams.OpenRandomWriter(cancellationToken);
            if (length > writer.Length)
            {
                SetLength(writer, length, cancellationToken);
            }
        }

        private void SetLength(RandomWriteEncryptingStream writer, long length, CancellationToken cancellationToken)
        {
            BlockRange range = writer.BlocksTouchedBySetLength(length);
            _turns.Close(range, cancellationToken);
            try
            {
                writer.SetLength(length);
            }
            finally
            {
                _streams.Publish(range, writer);
            }
        }

        /// <summary>Writes everything to the file that any handle has, as a sync of a normal file does.</summary>
        public void Flush(CancellationToken cancellationToken)
        {
            SaveOthers(cancellationToken);
            TakeOverNews();
            if (_streams.Writer != null)
            {
                _streams.Save(cancellationToken);
            }
        }

        /// <summary>Writes what the handle still has and closes its streams, even if that fails.</summary>
        /// <exception cref="OperationCanceledException">The handle is still open.</exception>
        public void Close(CancellationToken cancellationToken)
        {
            TakeOverNews();
            ISharedFileWriter? writer = _streams.Writer;
            BlockRange range = writer?.BlocksTouchedByClosing ?? BlockRange.None;
            try
            {
                if (writer is { OwnsExtension: true })
                {
                    SaveOthers(cancellationToken);
                    TakeOverNews();
                    range = writer.BlocksTouchedByClosing;
                }
            }
            catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
            {
                // The zeros cannot be written before the content of the others, so they are given up with this error.
                Discard();
                throw;
            }

            _turns.Close(range, cancellationToken);
            try
            {
                (writer as Stream)?.Dispose();
            }
            finally
            {
                try
                {
                    if (writer != null && !range.IsEmpty)
                    {
                        _content.Publish(_streams.View, range, writer);
                    }
                }
                finally
                {
                    Leave();
                }
            }
        }

        private static bool IsCancelled(Exception error, CancellationToken cancellationToken) =>
            error is OperationCanceledException && cancellationToken.IsCancellationRequested;

        /// <summary>Closes the streams without writing anything.</summary>
        public void Discard()
        {
            _streams.Abandon();
            Leave();
        }

        private void Leave()
        {
            IsClosed = true;
            _streams.Leave();
        }

        private void SaveOthers(CancellationToken cancellationToken) => _content.UnsavedOfOthers(_streams.View)?.Save(cancellationToken);

        /// <summary>For a handle that can do without: it sees what is stored.</summary>
        private bool TrySaveOthers(CancellationToken cancellationToken)
        {
            try
            {
                SaveOthers(cancellationToken);
                return true;
            }
            catch (Exception ex) when (!IsCancelled(ex, cancellationToken))
            {
                return false; // the handle that has the content reports the error when it is flushed or closed
            }
        }

        private void TakeOverNews() => _streams.Apply(_content.TakeNews(_streams.View));
    }
}
