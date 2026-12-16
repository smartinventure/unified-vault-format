using System.Security.Cryptography;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>A private key on P-384 as vault key, for ECDH-ES+A256KW recipients.</summary>
public sealed class EcdhPrivateKey : IRecipientKey
{
    private readonly ECDiffieHellman _privateKey;

    /// <summary>Uses a key pair, which still belongs to the caller and must not be disposed before this object's last use.</summary>
    /// <exception cref="ArgumentException">The key is not on P-384.</exception>
    public EcdhPrivateKey(ECDiffieHellman privateKey)
    {
        _ = P384Jwk.FromKey(privateKey);
        _privateKey = privateKey;
    }

    /// <inheritdoc />
    public bool CanUnwrap(JweRecipientEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return EcdhRecipient.Matches(entry);
    }

    /// <inheritdoc />
    public long GetCost(JweRecipientEntry entry) => 0;

    /// <inheritdoc />
    public byte[]? TryUnwrap(JweRecipientEntry entry)
    {
        if (!CanUnwrap(entry))
        {
            return null;
        }

        byte[] kek = EcdhRecipient.DeriveKek(entry, _privateKey);
        try
        {
            return KeyWrapping.TryUnwrap(kek, entry.EncryptedKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }
}
