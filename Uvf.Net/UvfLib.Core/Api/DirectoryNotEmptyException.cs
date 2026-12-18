namespace UvfLib.Core.Api;

/// <summary>
/// A directory that was to be deleted only if it is empty has content: entries, also ones that a listing leaves out, or a
/// file that is being created in it at that moment. Nothing was deleted.
/// </summary>
public sealed class DirectoryNotEmptyException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was found, without any cleartext name.</param>
    public DirectoryNotEmptyException(string message)
        : base(message)
    {
    }
}
