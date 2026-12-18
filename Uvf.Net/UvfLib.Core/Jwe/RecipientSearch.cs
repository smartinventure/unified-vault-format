using UvfLib.Core.Api;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Finds the recipient that a password or key belongs to. Nothing in the recipients array is authenticated at this
/// point, so an unusable entry is skipped, and the work is limited.
/// </summary>
internal static class RecipientSearch
{
    private const int ExpectedRank = 0;
    private const int AdminRank = 1;
    private const int OwnRank = 2;
    private const int ForeignRank = 3;

    /// <summary>
    /// Sorts the recipients by how likely the key belongs to them: the expected one, the administrator, ours, others;
    /// otherwise they stay in file order. <paramref name="expectedRecipient"/> is a user ID or kid and may be wrong.
    /// </summary>
    public static IEnumerable<JweRecipientEntry> Order(IEnumerable<JweRecipientEntry> recipients, string? expectedRecipient)
        => recipients.OrderBy(entry => RankOf(entry.KeyId, expectedRecipient));

    /// <summary>Tries the recipients in the given order. The caller wipes <paramref name="cek"/>.</summary>
    /// <exception cref="InvalidCredentialException">The password or key is wrong.</exception>
    /// <exception cref="InvalidVaultFileException">All recipients of the right kind are malformed.</exception>
    /// <exception cref="RecipientSearchLimitException">No recipient fitted within the limits.</exception>
    public static JweRecipientEntry Find(
        IEnumerable<JweRecipientEntry> recipients,
        IRecipientKey key,
        RecipientSearchLimits limits,
        out byte[] cek)
    {
        long remainingBudget = limits.KeyDerivationBudget;
        bool isLimitReached = false;
        bool hasUsable = false;
        bool hasMalformed = false;
        foreach (JweRecipientEntry entry in recipients.Where(key.CanUnwrap))
        {
            try
            {
                long cost = key.GetCost(entry);
                if (cost > remainingBudget)
                {
                    isLimitReached = true; // a cheaper one may still fit
                    continue;
                }

                remainingBudget -= cost;
                if (key.TryUnwrap(entry) is { } unwrapped)
                {
                    cek = unwrapped;
                    return entry;
                }

                hasUsable = true;
            }
            catch (InvalidVaultFileException)
            {
                hasMalformed = true;
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // The platform refused the entry's key material (a point, a key of an odd size): no key can open it.
                hasMalformed = true;
            }
        }

        throw CreateFailure(isLimitReached, isDamaged: hasMalformed && !hasUsable);
    }

    private static CryptoException CreateFailure(bool isLimitReached, bool isDamaged)
    {
        if (isLimitReached)
        {
            return new RecipientSearchLimitException();
        }

        return isDamaged
            ? new InvalidVaultFileException("No recipient that the password or key could belong to is well-formed.")
            : new InvalidCredentialException("The password or key does not open the vault file.");
    }

    private static int RankOf(string keyId, string? expectedRecipient)
    {
        if (expectedRecipient is not null && VaultKeyIds.IsNamedBy(keyId, expectedRecipient))
        {
            return ExpectedRank;
        }

        if (keyId == VaultKeyIds.Admin)
        {
            return AdminRank;
        }

        return VaultKeyIds.IsOurs(keyId) ? OwnRank : ForeignRank;
    }
}
