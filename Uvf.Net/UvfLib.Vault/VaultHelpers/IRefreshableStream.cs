namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>A stream that does not see by itself when others change the length of its file.</summary>
    internal interface IRefreshableStream
    {
        /// <summary>
        /// Asks the storage for the length again while the file is being opened or only read. A stream that writes
        /// keeps the length it knows, as a wrong answer would damage the file.
        /// </summary>
        void RefreshLength();
    }
}
