namespace UvfLib.Vault.VaultHelpers
{
    /// <summary>
    /// A stream over a file that can be written through to the disk like <see cref="FileStream.Flush(bool)"/>, for a stream
    /// that wraps a <see cref="FileStream"/>. Treated like a <see cref="FileStream"/> where the vault forces writes to disk
    /// or drops what was read ahead.
    /// </summary>
    public interface IDiskFlushable
    {
        /// <summary>Writes everything to the disk, like <c>Flush(true)</c> of a <see cref="FileStream"/>.</summary>
        void FlushToDisk();
    }
}
