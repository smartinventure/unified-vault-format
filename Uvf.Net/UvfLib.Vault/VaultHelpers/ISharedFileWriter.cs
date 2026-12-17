namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// A stream that writes a file which other handles may have open, too. It does no locking: whoever owns it lets the
    /// handles take turns, and needs to know before each call which blocks the call may change.
    /// </summary>
    internal interface ISharedFileWriter
    {
        /// <summary>The blocks whose current content only this stream knows; <see cref="Stream.Flush"/> saves them.</summary>
        BlockRange UnsavedBlocks { get; }

        /// <summary>The cleartext length that the file has for this stream.</summary>
        long Length { get; }

        /// <summary>The cleartext length of the stored blocks.</summary>
        long StoredLength { get; }

        /// <summary>The blocks that a write may change in the file, including those it may save from memory.</summary>
        BlockRange BlocksTouchedByWrite(long position, long count);

        /// <summary>The blocks that closing the stream may change.</summary>
        BlockRange BlocksTouchedByClosing { get; }

        /// <summary>Whether somebody extended the file, and the zeros are not written yet.</summary>
        bool IsExtended { get; }

        /// <summary>Whether it was this stream, so that it writes them when it is closed.</summary>
        bool OwnsExtension { get; }

        /// <summary>Closes the stream without saving anything: the content was replaced by somebody else.</summary>
        void Abandon();
    }
}
