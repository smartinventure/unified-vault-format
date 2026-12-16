using System.Security.Cryptography;
using System.Text.Json;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// The administrator's key encryption key for the next file, derived from the password with a fresh salt. Dispose it to
/// wipe the key.
/// </summary>
/// <remarks>
/// The salt is new for every file, so that the wrapped user keys of one file are worthless in all others: otherwise an
/// older copy of a user's entry, with a password that was replaced since, could be put into a newer file.
/// </remarks>
internal sealed class AdminKey : IDisposable
{
    private readonly byte[] _kek;
    private readonly Pbes2Parameters? _pbes2;
    private readonly ScryptParameters? _scrypt;

    /// <summary>Derives the key.</summary>
    /// <exception cref="ArgumentException">The cost is out of bounds.</exception>
    public AdminKey(PasswordKey password, KeyDerivationParameters cost)
    {
        if (cost.Method == KeyDerivationMethod.Scrypt)
        {
            _scrypt = new ScryptParameters(cost.ScryptN, cost.ScryptR, cost.ScryptP);
        }
        else
        {
            _pbes2 = Pbes2Parameters.CreateNew(cost.Pbkdf2Iterations);
        }

        _kek = Derive(password);
    }

    /// <summary>Whether this is the key of the given password.</summary>
    public bool IsFrom(PasswordKey password)
    {
        byte[] candidate = Derive(password);
        bool isSame = CryptographicOperations.FixedTimeEquals(candidate, _kek);
        CryptographicOperations.ZeroMemory(candidate);
        return isSame;
    }

    /// <summary>Creates the administrator's recipient.</summary>
    public JweRecipientEntry Wrap(string keyId, byte[] cek)
        => _scrypt is null
            ? PasswordRecipient.Wrap(keyId, _pbes2!, _kek, cek)
            : ScryptRecipient.Wrap(keyId, _scrypt, _kek, cek);

    /// <summary>Unwraps the content encryption key from such a recipient without deriving the key again.</summary>
    public byte[]? TryUnwrap(JweRecipientEntry entry) => KeyWrapping.TryUnwrap(_kek, entry.EncryptedKey);

    /// <summary>
    /// Commits algorithm and cost in the administrator's recipientDetails and leaves other members alone, except one
    /// that only password users have.
    /// </summary>
    public void WriteTo(RecipientDetails details)
    {
        details.Other.Remove(PasswordUserDetails.MemberName);
        if (_scrypt is null)
        {
            details.Alg = KeyAlgorithm.Pbes2;
            AdminKeyCost.Write(details, _pbes2!);
            return;
        }

        details.Alg = KeyAlgorithm.AesKeyWrap;
        foreach ((string name, JsonElement value) in ScryptRecipient.CreateDetails(_scrypt).Other)
        {
            details.Other[name] = value;
        }
    }

    /// <summary>The escrow for the keys of the password users in the same file. The caller disposes it.</summary>
    public UserKekEscrow CreateEscrow() => new(_kek);

    /// <inheritdoc />
    public void Dispose() => CryptographicOperations.ZeroMemory(_kek);

    private byte[] Derive(PasswordKey password)
        => _scrypt is null ? password.DeriveKek(_pbes2!) : password.DeriveKek(_scrypt);
}
