namespace UvfLib.Core.Api;

/// <summary>
/// A file is being read or written through the vault at this moment, so a call that does not wait for it refuses. Thrown
/// when a Cryptomator directory is deleted with such a file inside (what was deleted before stays deleted), and inside
/// a UVF listing when the sync-conflict copy it would rename is open (the listing skips that entry). Deleting or moving
/// a single file waits for it instead. The call can be repeated.
/// </summary>
public sealed class FileBusyException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is busy, without any cleartext name.</param>
    public FileBusyException(string message)
        : base(message)
    {
    }
}
