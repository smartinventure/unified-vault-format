using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Master.Decorators
{
    /// <summary>What a handle has to take over from the others.</summary>
    /// <param name="IsReplaced">The file has another header now, and the rest of this is of no use.</param>
    /// <param name="Changed">The blocks they may have changed.</param>
    /// <param name="Length">The length now.</param>
    /// <param name="OwnsExtension">Whether the handle still has to write the zeros of an extension.</param>
    internal readonly record struct ContentNews(bool IsReplaced, BlockRange Changed, ContentLength Length, bool OwnsExtension);
}
