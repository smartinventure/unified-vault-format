namespace UvfLib.Core.Api;

/// <summary>
/// A file that was to be deleted or moved, or a file inside a directory that was to be deleted, is being read or written
/// through the vault at this moment, so the call does not wait for it and refuses. What was done before stays done; the
/// call can be repeated.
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
