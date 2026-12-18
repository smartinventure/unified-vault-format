using UvfLib.Vault;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// The crypto streams of one handle: opens them, changes from one to another, and keeps them up to date with what other
    /// handles do. Writes into an empty file from its start use the fast sequential stream. Any other write, and any read
    /// after a write, goes through the chunk-aware stream, which keeps the file's header and encrypts only the chunks it
    /// changes.
    /// </summary>
    /// <remarks>
    /// Locks nothing. Everything here needs the turn of the file, except <see cref="Read"/> and <see cref="Apply"/>, for
    /// which a registered read is enough.
    /// </remarks>
    internal sealed class CryptoStreams : IUnsavedContent
    {
        private readonly VaultHandler _vault;
        private readonly Stream _file;
        private readonly FileTurns _turns;
        private readonly SharedContent _content;

        private EncryptingStream? _sequential;
        private RandomWriteEncryptingStream? _random;
        private DecryptingStream? _reader;
        private bool _isOvertaken; // others changed the file, so the sequential stream cannot go on
        private bool _hasHadContent;

        public CryptoStreams(VaultHandler vault, OpenedFile file)
        {
            _vault = vault;
            _file = file.Stream;
            _turns = file.State.Turns;
            _content = file.State.Content;
            View = new ContentView(this);
            _content.Join(View);
        }

        /// <summary>The place of this handle among those of the file.</summary>
        public ContentView View { get; }

        public ISharedFileWriter? Writer => (ISharedFileWriter?)_random ?? _sequential;

        public bool CanRead => _sequential == null && (_random != null || _reader != null);

        /// <summary>Whether reading these blocks needs nothing but the buffer of the stream that only reads.</summary>
        public bool Holds(BlockRange range) => Writer == null && _reader != null && _reader.Holds(range);

        public int Read(long offset, Span<byte> destination)
        {
            Stream? stream = _random ?? (Stream?)_reader;
            if (stream == null)
            {
                return 0; // somebody emptied the file
            }

            stream.Seek(offset, SeekOrigin.Begin);
            return stream.Read(destination);
        }

        /// <summary>Opens a stream that can read, unless there is one.</summary>
        public void OpenReader(CancellationToken cancellationToken)
        {
            if (_sequential != null)
            {
                SwitchToRandomAccess(cancellationToken);
            }
            else if (_random == null && _reader == null && (_file.Length > 0 || !_hasHadContent))
            {
                _file.Position = 0;
                _reader = (DecryptingStream)_vault.GetDecryptingStream(_file, leaveOpen: true);
                _reader.Refresh(_content.Found(View, _reader.Length), BlockRange.None);
                _hasHadContent = true;
            }
        }

        /// <summary>The stream for a write at the offset; null is the end.</summary>
        public ISharedFileWriter WriterFor(long? offset, CancellationToken cancellationToken)
        {
            if (_sequential != null)
            {
                bool continues = !_isOvertaken && (offset == null || offset == _sequential.Position);
                return continues ? _sequential : OpenRandomWriter(cancellationToken);
            }

            return _random ?? OpenWriter(startsAtBeginning: offset is null or 0, cancellationToken);
        }

        /// <summary>The stream for changes anywhere in the file.</summary>
        public RandomWriteEncryptingStream OpenRandomWriter(CancellationToken cancellationToken)
        {
            if (_sequential != null)
            {
                SwitchToRandomAccess(cancellationToken);
            }

            return _random ?? (RandomWriteEncryptingStream)OpenWriter(startsAtBeginning: false, cancellationToken);
        }

        /// <summary>The file is empty if it is a new one of a Cryptomator vault; its header is written later.</summary>
        public ISharedFileWriter OpenWriter(bool startsAtBeginning, CancellationToken cancellationToken)
        {
            bool isNew = _file.Length == 0;
            if (isNew)
            {
                if (_content.UnsavedOfOthers(View) != null)
                {
                    // A header of its own would make the content of the other handle unreadable.
                    throw new IOException("The file is empty, as another handle could not save what it has written.");
                }

                _turns.Close(BlockRange.All, cancellationToken); // opening it can write the header
            }

            try
            {
                Stream stream = _vault.GetFirstWriteStream(_file, startsAtBeginning && !_content.IsExtended, out bool isSequential);
                _reader?.Dispose();
                _reader = null;
                _sequential = isSequential ? (EncryptingStream)stream : null;
                _random = isSequential ? null : (RandomWriteEncryptingStream)stream;
                _isOvertaken = false;
                _hasHadContent = true;

                ISharedFileWriter writer = Writer!;
                if (isNew)
                {
                    _content.Publish(View, BlockRange.All, writer);
                }
                else
                {
                    ContentLength length = _content.Found(View, writer.StoredLength);
                    _random?.Refresh(length, BlockRange.None, ownsExtension: false);
                }

                return writer;
            }
            finally
            {
                _turns.Reopen();
            }
        }

        /// <inheritdoc/>
        public void Save(CancellationToken cancellationToken)
        {
            if (_isOvertaken)
            {
                // Another handle has written since, and all that this one had was saved before that. Its stream still has
                // the old length, which must not become that of the file again.
                _file.Flush();
                return;
            }

            ISharedFileWriter writer = Writer!;
            BlockRange range = writer.UnsavedBlocks;
            _turns.Close(range, cancellationToken);
            try
            {
                ((Stream)writer).Flush();
            }
            finally
            {
                Publish(range, writer);
            }
        }

        /// <summary>Tells the other handles about a write, also about one that failed, and lets the readers in again.</summary>
        public void Publish(BlockRange changed, ISharedFileWriter writer)
        {
            try
            {
                _content.Publish(View, changed, writer);
            }
            finally
            {
                _turns.Reopen();
            }
        }

        /// <summary>Takes over what the other handles did.</summary>
        public void Apply(ContentNews news)
        {
            if (news.IsReplaced)
            {
                Abandon();
            }
            else if (!news.Changed.IsEmpty)
            {
                _reader?.Refresh(news.Length, news.Changed);
                _random?.Refresh(news.Length, news.Changed, news.OwnsExtension);
                _isOvertaken = _sequential != null;
            }
        }

        /// <summary>For reading although another handle could not save what it has.</summary>
        public void ShowOnlyStoredContent()
        {
            long? stored = _random?.StoredLength ?? _reader?.StoredLength;
            if (stored is long length)
            {
                _reader?.Refresh(new ContentLength(length, length), BlockRange.None);
                _random?.Refresh(new ContentLength(length, length), BlockRange.None, ownsExtension: false);
                _content.KeepNews(View);
            }
        }

        /// <summary>Closes the streams without writing anything.</summary>
        public void Abandon()
        {
            Writer?.Abandon();
            _reader?.Dispose();
            _random = null;
            _sequential = null;
            _reader = null;
        }

        /// <summary>Ends the part of this handle in the file. What the writer had to store was stored before.</summary>
        public void Leave()
        {
            _reader?.Dispose();
            _content.Leave(View);
        }

        /// <summary>Finishes the sequential stream, which writes its last partial chunk, and goes on in the same file.</summary>
        private void SwitchToRandomAccess(CancellationToken cancellationToken)
        {
            Save(cancellationToken);
            EncryptingStream finished = _sequential!;
            _sequential = null;
            finished.Dispose();
            OpenWriter(startsAtBeginning: false, cancellationToken);
        }
    }
}
