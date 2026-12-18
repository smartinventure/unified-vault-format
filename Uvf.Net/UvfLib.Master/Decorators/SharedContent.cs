using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// What the handles of one file have to know about each other's cleartext: its length, which blocks changed, and who has
    /// content that is not stored yet. At most one handle has such content, as another one lets it be saved before it
    /// writes. Everything but reading news and the length needs the turn of the file.
    /// </summary>
    internal sealed class SharedContent
    {
        private readonly object _lock = new();
        private readonly List<ContentView> _views = [];
        private ContentLength _length;
        private bool _isLengthKnown;
        private volatile ContentView? _unsavedBy;
        private BlockRange _unsaved;
        private ContentView? _extendedBy;

        /// <summary>The length that every handle sees; null if none has looked at the content yet.</summary>
        public long? Length
        {
            get
            {
                lock (_lock)
                {
                    return _isLengthKnown ? _length.Visible : null;
                }
            }
        }

        /// <summary>Whether a handle has the file open.</summary>
        public bool HasHandles
        {
            get
            {
                lock (_lock)
                {
                    return _views.Count > 0;
                }
            }
        }

        /// <summary>Whether the file has zeros at the end which are not stored.</summary>
        public bool IsExtended
        {
            get
            {
                lock (_lock)
                {
                    return _extendedBy != null;
                }
            }
        }

        public void Join(ContentView view)
        {
            lock (_lock)
            {
                _views.Add(view);
            }
        }

        /// <summary>Forgets a handle. What it could not store is lost.</summary>
        public void Leave(ContentView view)
        {
            lock (_lock)
            {
                _views.Remove(view);
                if (_unsavedBy != view && _extendedBy != view)
                {
                    return;
                }

                _unsavedBy = _unsavedBy == view ? null : _unsavedBy;
                _extendedBy = _extendedBy == view ? null : _extendedBy;
                if (_unsavedBy == null && _extendedBy == null)
                {
                    _length = _length with { Visible = _length.Stored };
                }

                Tell(view, BlockRange.All);
            }
        }

        /// <summary>The handle whose content is not stored, unless it is the asking one; null asks for any.</summary>
        public IUnsavedContent? UnsavedOfOthers(ContentView? view)
        {
            lock (_lock)
            {
                return _unsavedBy == view ? null : _unsavedBy?.Owner;
            }
        }

        /// <summary>
        /// Whether a handle may read without taking over anything: nobody has unsaved content, and there are no news. Needs no
        /// lock, as a writer says here what it changed before it lets readers in again, and before its call returns.
        /// </summary>
        public bool IsCurrent(ContentView view) => _unsavedBy == null && !view.HasNews;

        /// <summary>
        /// The news for a handle that reads these blocks without the turn. It must get the turn first if its streams are of no
        /// use any more, if the blocks are not stored, or if it has unsaved content itself, which others may save meanwhile.
        /// </summary>
        public bool TryTakeNews(ContentView view, BlockRange range, out ContentNews news)
        {
            lock (_lock)
            {
                bool needsTurn = view.IsReplaced || _unsavedBy == view || (_unsavedBy != null && _unsaved.Overlaps(range));
                news = needsTurn ? default : Take(view);
                return !needsTurn;
            }
        }

        public ContentNews TakeNews(ContentView view)
        {
            lock (_lock)
            {
                return Take(view);
            }
        }

        /// <summary>The handle has not taken over everything, so it must look at all of it next time.</summary>
        public void KeepNews(ContentView view)
        {
            lock (_lock)
            {
                view.Changed = BlockRange.All;
            }
        }

        /// <summary>
        /// A handle has opened the content and found this length. Another one than known means that somebody outside of this
        /// vault instance changed the file.
        /// </summary>
        public ContentLength Found(ContentView view, long storedLength)
        {
            lock (_lock)
            {
                if (!_isLengthKnown || _length.Stored != storedLength)
                {
                    bool hasMore = _unsavedBy != null || _extendedBy != null;
                    _length = new ContentLength(storedLength, hasMore ? Math.Max(_length.Visible, storedLength) : storedLength);
                    _isLengthKnown = true;
                    Tell(view, BlockRange.All);
                }

                return _length;
            }
        }

        /// <summary>A handle has written, or at least tried to.</summary>
        /// <param name="view">The handle.</param>
        /// <param name="changed">The blocks that may be different now.</param>
        /// <param name="writer">Its stream.</param>
        public void Publish(ContentView view, BlockRange changed, ISharedFileWriter writer)
        {
            lock (_lock)
            {
                _length = new ContentLength(writer.StoredLength, writer.Length);
                _isLengthKnown = true;
                _unsaved = writer.UnsavedBlocks;
                _unsavedBy = _unsaved.IsEmpty ? null : view; // nobody else has any: it was saved before
                if (!writer.IsExtended)
                {
                    _extendedBy = null;
                }
                else if (writer.OwnsExtension)
                {
                    _extendedBy = view;
                }

                Tell(view, changed);
            }
        }

        /// <summary>The file was emptied, by opening it. Nothing that a handle knows about its content is right any more.</summary>
        public void Replace()
        {
            lock (_lock)
            {
                _isLengthKnown = false;
                _length = default;
                _unsavedBy = null;
                _extendedBy = null;
                foreach (ContentView view in _views)
                {
                    view.IsReplaced = true;
                }
            }
        }

        private ContentNews Take(ContentView view)
        {
            var news = new ContentNews(view.IsReplaced, view.Changed, _length, _extendedBy == view);
            view.IsReplaced = false;
            view.Changed = BlockRange.None;
            return news;
        }

        private void Tell(ContentView teller, BlockRange changed)
        {
            if (changed.IsEmpty)
            {
                return;
            }

            foreach (ContentView view in _views)
            {
                if (view != teller)
                {
                    view.Changed = view.Changed.Hull(changed);
                }
            }
        }
    }
}
