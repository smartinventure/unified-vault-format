namespace UvfLib.Core.Api;

/// <summary>
/// A cleartext name of a file, directory or symlink is not allowed. The message says why, but never contains the name,
/// so that it can be logged.
/// </summary>
public class InvalidNameException : CryptoException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The rule the name breaks, without the name.</param>
    public InvalidNameException(string message) : base(message) { }
}
