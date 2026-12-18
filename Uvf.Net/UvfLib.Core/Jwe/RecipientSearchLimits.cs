namespace UvfLib.Core.Jwe;

/// <summary>Bounds the work for finding the recipient a password or key belongs to.</summary>
/// <param name="KeyDerivationBudget">Total cost of all key derivations in PBKDF2-SHA512 iterations.</param>
internal sealed record RecipientSearchLimits(long KeyDerivationBudget)
{
    /// <summary>
    /// Measured on an RK3588: 1.04 million iterations per second on a fast core, so the budget lasts 29 seconds there
    /// (70 on a slow core). It covers an administrator and 50 users at 210,000 iterations with both forms of a password
    /// (21.4 million), and more than the most expensive single recipient, so the first one is always tried.
    /// Key agreements cost nothing here: <see cref="JweFile.MaxRecipients"/> of them take 2 to 4 seconds.
    /// </summary>
    public static RecipientSearchLimits Default { get; } = new(KeyDerivationBudget: 30_000_000);
}
