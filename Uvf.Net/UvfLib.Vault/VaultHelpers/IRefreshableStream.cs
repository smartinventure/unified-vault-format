namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>A stream that remembers the length of its file and therefore misses changes through other handles.</summary>
    internal interface IRefreshableStream
    {
        /// <summary>
        /// Lets the next look at the length ask the storage again. What this stream itself wrote still counts, as a
        /// storage may report it only later.
        /// </summary>
        void RefreshLength();
    }
}
