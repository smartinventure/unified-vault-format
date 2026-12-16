using UvfLib.Core.Api;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Wraps the content encryption key of a new file for the users. It uses only what the recipientDetails of the
/// validated file commit to, or what the administrator has just set, and never an unprotected header.
/// </summary>
internal sealed class RecipientWriter
{
    /// <summary>The escrow of the file that was read. Null if there is none, because the vault is new.</summary>
    public required UserKekEscrow? CurrentEscrow { get; init; }

    /// <summary>The escrow of the file that is written.</summary>
    public required UserKekEscrow NextEscrow { get; init; }

    /// <summary>The keys of new passwords by kid.</summary>
    public required IReadOnlyDictionary<string, PasswordUserKey> NewKeys { get; init; }

    /// <summary>The content encryption key. The caller wipes it.</summary>
    public required byte[] ContentKey { get; init; }

    /// <summary>Creates the recipient and updates its <paramref name="details"/>.</summary>
    /// <exception cref="RecipientNotRewrappableException">The key can't be wrapped for this recipient.</exception>
    public JweRecipientEntry Write(string keyId, RecipientDetails details)
    {
        if (NewKeys.TryGetValue(keyId, out PasswordUserKey? newKey))
        {
            return newKey.Wrap(keyId, details, NextEscrow, ContentKey);
        }

        return details.Alg switch
        {
            KeyAlgorithm.Pbes2 => WritePasswordUser(keyId, details),
            KeyAlgorithm.EcdhEs => WritePublicKeyUser(keyId, details),
            _ => throw new RecipientNotRewrappableException(keyId, "Its algorithm is not supported, or its key is not known."),
        };
    }

    private JweRecipientEntry WritePasswordUser(string keyId, RecipientDetails details)
    {
        if (PasswordUserDetails.TryRead(details) is not { } user || CurrentEscrow is null)
        {
            throw new RecipientNotRewrappableException(keyId, "The key of its password is not known.");
        }

        using PasswordUserKey key = PasswordUserKey.TryRecover(CurrentEscrow, keyId, user)
            ?? throw new RecipientNotRewrappableException(keyId, "Its entry was altered or belongs to another user.");
        return key.Wrap(keyId, details, NextEscrow, ContentKey);
    }

    private JweRecipientEntry WritePublicKeyUser(string keyId, RecipientDetails details)
    {
        // Only somebody who put the own key in the place of a password user's entry writes this.
        if (keyId.StartsWith(VaultKeyIds.PasswordUserPrefix, StringComparison.Ordinal))
        {
            throw new RecipientNotRewrappableException(keyId, "The entry of a password user contains a public key.");
        }

        return EcdhRecipient.Wrap(keyId, ReadPublicKey(keyId, details), ContentKey);
    }

    private static P384Jwk ReadPublicKey(string keyId, RecipientDetails details)
    {
        try
        {
            return P384Jwk.Parse(details.Jwk!.Value); // the validator requires it for this algorithm
        }
        catch (InvalidVaultFileException)
        {
            throw new RecipientNotRewrappableException(keyId, "Its public key is malformed or not on the curve P-384.");
        }
    }
}
