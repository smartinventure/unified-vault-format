using System.Security.Cryptography;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>The key encryption key of a password user, with the parameters it was derived with. Dispose it to wipe the key.</summary>
internal sealed class PasswordUserKey : IDisposable
{
    private readonly byte[] _kek;

    private PasswordUserKey(Pbes2Parameters parameters, byte[] kek)
    {
        Parameters = parameters;
        _kek = kek;
    }

    public Pbes2Parameters Parameters { get; }

    /// <summary>Derives the key of a new password with a fresh salt.</summary>
    public static PasswordUserKey CreateNew(PasswordKey password, int iterations)
    {
        Pbes2Parameters parameters = Pbes2Parameters.CreateNew(iterations);
        return new PasswordUserKey(parameters, password.DeriveKek(parameters));
    }

    /// <summary>Recovers the key of an existing user. Returns null if the entry was altered or belongs to another kid.</summary>
    public static PasswordUserKey? TryRecover(UserKekEscrow escrow, string keyId, PasswordUserDetails details)
        => escrow.TryUnwrap(keyId, details.Parameters, details.WrappedKek) is { } kek
            ? new PasswordUserKey(details.Parameters, kek)
            : null;

    /// <summary>Creates the recipient, and stores the key for the administrator in the recipientDetails.</summary>
    public JweRecipientEntry Wrap(string keyId, RecipientDetails details, UserKekEscrow escrow, byte[] cek)
    {
        new PasswordUserDetails(Parameters, escrow.Wrap(keyId, Parameters, _kek)).WriteTo(details);
        return PasswordRecipient.Wrap(keyId, Parameters, _kek, cek);
    }

    /// <inheritdoc />
    public void Dispose() => CryptographicOperations.ZeroMemory(_kek);
}
