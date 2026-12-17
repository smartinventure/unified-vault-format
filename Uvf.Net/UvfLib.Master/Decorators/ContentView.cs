using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>One handle's view of the content that it shares. Everything but <see cref="HasNews"/> belongs to <see cref="SharedContent"/>.</summary>
    internal sealed class ContentView(IUnsavedContent owner)
    {
        private BlockRange _changed;
        private bool _isReplaced;
        private volatile bool _hasNews;

        public IUnsavedContent Owner => owner;

        /// <summary>Whether there is anything to take over. Can be read without a lock.</summary>
        public bool HasNews => _hasNews;

        /// <summary>The blocks that others may have changed since the handle took over the news.</summary>
        public BlockRange Changed
        {
            get => _changed;
            set
            {
                _changed = value;
                _hasNews = _isReplaced || !value.IsEmpty;
            }
        }

        /// <summary>The file was emptied, so the streams of the handle are of no use any more.</summary>
        public bool IsReplaced
        {
            get => _isReplaced;
            set
            {
                _isReplaced = value;
                _hasNews = value || !_changed.IsEmpty;
            }
        }
    }
}
