using System.Security.Cryptography;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>A password as vault key, for PBES2 and for scrypt recipients. Dispose it to wipe the password.</summary>
public sealed class PasswordKey : IRecipientKey, IDisposable
{
    private readonly byte[] _normalized;

    // Only set if it differs: other applications may have used the password without normalizing it.
    private readonly byte[]? _asTyped;
    private bool _isDisposed;

    /// <summary>Copies the password; the caller wipes <paramref name="password"/>.</summary>
    /// <exception cref="Api.InvalidPassphraseException">The password is not valid Unicode.</exception>
    /// <exception cref="PlatformNotSupportedException">The password is not ASCII, and .NET runs without ICU.</exception>
    public PasswordKey(char[] password)
    {
        ArgumentNullException.ThrowIfNull(password);
        _normalized = PasswordEncoding.ToNormalizedUtf8(password);
        byte[] asTyped = PasswordEncoding.ToUtf8(password);
        if (asTyped.AsSpan().SequenceEqual(_normalized))
        {
            CryptographicOperations.ZeroMemory(asTyped);
        }
        else
        {
            _asTyped = asTyped;
        }
    }

    /// <summary>Derives the key encryption key of a PBES2 recipient that is to be written. The caller wipes it.</summary>
    public byte[] DeriveKek(Pbes2Parameters parameters)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return PasswordRecipient.DeriveKek(_normalized, parameters);
    }

    /// <summary>Derives the key encryption key of a scrypt recipient that is to be written. The caller wipes it.</summary>
    public byte[] DeriveKek(ScryptParameters parameters)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return ScryptRecipient.DeriveKek(_normalized, parameters);
    }

    /// <inheritdoc />
    public bool CanUnwrap(JweRecipientEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return PasswordRecipient.Matches(entry) || ScryptRecipient.Matches(entry);
    }

    /// <inheritdoc />
    public long GetCost(JweRecipientEntry entry)
    {
        if (!CanUnwrap(entry))
        {
            return 0;
        }

        KeyWrapping.EnsureWrappedKeyLength(entry.EncryptedKey);
        long costOfOneForm = PasswordRecipient.Matches(entry)
            ? Pbes2Parameters.Read(entry.Members).Iterations
            : ScryptRecipient.ReadParameters(entry).CostInIterations;
        return _asTyped is null ? costOfOneForm : costOfOneForm * 2;
    }

    /// <inheritdoc />
    public byte[]? TryUnwrap(JweRecipientEntry entry)
    {
        byte[]? cek = TryUnwrap(entry, out byte[]? kek);
        CryptographicOperations.ZeroMemory(kek);
        return cek;
    }

    /// <summary>
    /// Like <see cref="TryUnwrap(JweRecipientEntry)"/>, but also returns the key encryption key that fitted, from which
    /// a <see cref="UserKekEscrow"/> is created. The caller wipes both.
    /// </summary>
    /// <exception cref="Api.InvalidVaultFileException">The entry is malformed, or its parameters are out of bounds.</exception>
    public byte[]? TryUnwrap(JweRecipientEntry entry, out byte[]? kek)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        kek = null;
        if (!CanUnwrap(entry))
        {
            return null;
        }

        KeyWrapping.EnsureWrappedKeyLength(entry.EncryptedKey);
        Func<byte[], byte[]> deriveKek = CreateKeyDerivation(entry);
        return TryUnwrap(entry, deriveKek, _normalized, out kek)
            ?? (_asTyped is null ? null : TryUnwrap(entry, deriveKek, _asTyped, out kek));
    }

    /// <summary>Wipes the password.</summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_normalized);
        CryptographicOperations.ZeroMemory(_asTyped);
        _isDisposed = true;
    }

    // Reads and checks the parameters once, before any key is derived.
    private static Func<byte[], byte[]> CreateKeyDerivation(JweRecipientEntry entry)
    {
        if (PasswordRecipient.Matches(entry))
        {
            Pbes2Parameters pbes2 = Pbes2Parameters.Read(entry.Members);
            return password => PasswordRecipient.DeriveKek(password, pbes2);
        }

        ScryptParameters scrypt = ScryptRecipient.ReadParameters(entry);
        return password => ScryptRecipient.DeriveKek(password, scrypt);
    }

    private static byte[]? TryUnwrap(
        JweRecipientEntry entry,
        Func<byte[], byte[]> deriveKek,
        byte[] password,
        out byte[]? kek)
    {
        kek = null;
        byte[] candidate = deriveKek(password);
        byte[]? cek = null;
        try
        {
            cek = KeyWrapping.TryUnwrap(candidate, entry.EncryptedKey);
            return cek;
        }
        finally
        {
            if (cek is null)
            {
                CryptographicOperations.ZeroMemory(candidate);
            }
            else
            {
                kek = candidate;
            }
        }
    }
}
