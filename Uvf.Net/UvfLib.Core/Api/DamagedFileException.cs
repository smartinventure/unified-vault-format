namespace UvfLib.Core.Api;

/// <summary>
/// A file of the vault is damaged: its header or a block of its content fails authentication, it is shorter than its
/// header or ends inside a block, or its header names a seed the vault does not have. An error of the storage is never
/// reported this way. The inner exception tells what was found.
/// </summary>
public sealed class DamagedFileException : IOException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is damaged, without any cleartext.</param>
    /// <param name="innerException">The error of the decryption.</param>
    public DamagedFileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
