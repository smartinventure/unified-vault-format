using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// Wraps the key encryption keys (KEKs) of password users for the administrator, who needs them to write vault.uvf
/// without knowing the users' passwords. Dispose it to wipe the key.
/// </summary>
/// <remarks>
/// Whoever held the admin password can have copied the user KEKs, and can open later versions of vault.uvf with them
/// even after the admin password was changed. Only new passwords for all users end that.
/// </remarks>
public sealed class UserKekEscrow : IDisposable
{
    private static readonly byte[] Info = Encoding.ASCII.GetBytes(UvfSpec.VendorPrefix + "userKekWrapping");

    private readonly byte[] _key = new byte[KeyWrapping.KeyLength];
    private bool _isDisposed;

    /// <summary>Derives the escrow key from the admin KEK that unwraps the CEK of the same file. The caller wipes the KEK.</summary>
    public UserKekEscrow(ReadOnlySpan<byte> adminKek)
    {
        if (adminKek.Length != KeyWrapping.KeyLength)
        {
            throw new ArgumentException($"The key has {KeyWrapping.KeyLength} bytes.", nameof(adminKek));
        }

        HKDF.DeriveKey(HashAlgorithmName.SHA512, adminKek, _key, salt: ReadOnlySpan<byte>.Empty, Info);
    }

    /// <summary>Wraps the KEK of a user for the encrypted payload.</summary>
    public byte[] Wrap(byte[] userKek)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        return KeyWrapping.Wrap(_key, userKek);
    }

    /// <summary>Recovers the KEK of a user, which the caller wipes. Null if it was wrapped with another admin password.</summary>
    /// <exception cref="Api.InvalidVaultFileException">The wrapped key does not have the right length.</exception>
    public byte[]? TryUnwrap(byte[] wrappedKek)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(wrappedKek);
        return KeyWrapping.TryUnwrap(_key, wrappedKek);
    }

    /// <summary>Wipes the escrow key.</summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_key);
        _isDisposed = true;
    }
}
