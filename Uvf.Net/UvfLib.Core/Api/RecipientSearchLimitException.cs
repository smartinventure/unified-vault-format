namespace UvfLib.Core.Api;

/// <summary>
/// None of the recipients that were tried fits the password or key, and others were not tried because that would have
/// taken too long. Naming the expected recipient makes sure that it is tried.
/// </summary>
public sealed class RecipientSearchLimitException : CryptoException
{
    /// <summary>Creates the exception.</summary>
    public RecipientSearchLimitException()
        : base("The search for a recipient that fits the password or key was stopped at its limit. Name the expected user.")
    {
    }
}
