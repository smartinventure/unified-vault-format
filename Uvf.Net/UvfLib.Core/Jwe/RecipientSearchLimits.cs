namespace UvfLib.Core.Jwe;

/// <summary>Bounds the work for finding the recipient a password or key belongs to.</summary>
/// <param name="KeyDerivationBudget">Total cost of all key derivations in PBKDF2-SHA512 iterations.</param>
/// <param name="MaxRecipients">Highest number of recipients that are tried, whatever they cost.</param>
internal sealed record RecipientSearchLimits(long KeyDerivationBudget, int MaxRecipients)
{
    /// <summary>
    /// Measured on an RK3588: 1.04 million iterations per second on a fast core, so the budget lasts 29 seconds there
    /// (70 on a slow core). It covers an administrator and 50 users at 210,000 iterations with both forms of a password
    /// (21.4 million), and more than the most expensive single recipient, so the first one is always tried. A thousand
    /// key agreements on P-384 take 2 to 4 seconds.
    /// </summary>
    public static RecipientSearchLimits Default { get; } = new(KeyDerivationBudget: 30_000_000, MaxRecipients: 1_000);
}
