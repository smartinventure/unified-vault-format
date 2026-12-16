using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// Wraps the key encryption keys (KEKs) of password users for the administrator, who needs them to write vault.uvf
/// without knowing the users' passwords. Dispose it to wipe the key material.
/// </summary>
/// <remarks>
/// <para>
/// Every recipientDetails entry has its own escrow key, which is bound to the entry's kid and key derivation
/// parameters: HKDF-SHA512 of the admin KEK with an empty salt, 32 bytes, and the info
/// "io.speedbits.uvf.userKekWrapping" || 0x00 || uint32(length of kid) || kid in UTF-8 || uint32(length of p2s) || p2s
/// || uint32(p2c), integers in big-endian order. Every recipient can write a payload; the binding keeps a user from
/// copying the own KEK into another user's entry to survive a removal, and from changing parameters of other users.
/// </para>
/// <para>
/// Whoever held the admin password can have copied the user KEKs, and can open later versions of vault.uvf with them
/// even after the admin password was changed. Only new passwords for all users end that.
/// </para>
/// </remarks>
public sealed class UserKekEscrow : IDisposable
{
    private const byte LabelTerminator = 0;

    private static readonly byte[] Label = Encoding.ASCII.GetBytes(UvfSpec.VendorPrefix + "userKekWrapping");
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // The result of HKDF-Extract, from which the key of each entry is expanded.
    private readonly byte[] _pseudoRandomKey = new byte[SHA512.HashSizeInBytes];
    private bool _isDisposed;

    /// <summary>Uses the admin KEK that unwraps the CEK of the same file. The caller wipes it.</summary>
    public UserKekEscrow(ReadOnlySpan<byte> adminKek)
    {
        if (adminKek.Length != KeyWrapping.KeyLength)
        {
            throw new ArgumentException($"The key has {KeyWrapping.KeyLength} bytes.", nameof(adminKek));
        }

        HKDF.Extract(HashAlgorithmName.SHA512, adminKek, salt: ReadOnlySpan<byte>.Empty, _pseudoRandomKey);
    }

    /// <summary>Wraps the KEK of a user for the recipientDetails entry with this kid and these parameters.</summary>
    public byte[] Wrap(string keyId, Pbes2Parameters parameters, byte[] userKek)
    {
        byte[] escrowKey = DeriveEscrowKey(keyId, parameters);
        try
        {
            return KeyWrapping.Wrap(escrowKey, userKek);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(escrowKey);
        }
    }

    /// <summary>
    /// Recovers the KEK of a user, which the caller wipes. Returns null if it was wrapped with another admin password,
    /// or if the entry was altered: the wrapped KEK belongs to another kid, or p2s or p2c were changed.
    /// </summary>
    /// <exception cref="Api.InvalidVaultFileException">The wrapped key does not have the right length.</exception>
    public byte[]? TryUnwrap(string keyId, Pbes2Parameters parameters, byte[] wrappedKek)
    {
        ArgumentNullException.ThrowIfNull(wrappedKek);
        byte[] escrowKey = DeriveEscrowKey(keyId, parameters);
        try
        {
            return KeyWrapping.TryUnwrap(escrowKey, wrappedKek);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(escrowKey);
        }
    }

    /// <summary>Wipes the key material.</summary>
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_pseudoRandomKey);
        _isDisposed = true;
    }

    private byte[] DeriveEscrowKey(string keyId, Pbes2Parameters parameters)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(parameters);
        return HKDF.Expand(HashAlgorithmName.SHA512, _pseudoRandomKey, KeyWrapping.KeyLength, CreateInfo(keyId, parameters));
    }

    private static byte[] CreateInfo(string keyId, Pbes2Parameters parameters)
    {
        byte[] encodedKeyId = StrictUtf8.GetBytes(keyId);
        byte[] salt = parameters.Salt;
        return Label.Append(LabelTerminator)
            .Concat(ToBigEndian(encodedKeyId.Length)).Concat(encodedKeyId)
            .Concat(ToBigEndian(salt.Length)).Concat(salt)
            .Concat(ToBigEndian(parameters.Iterations))
            .ToArray();
    }

    private static byte[] ToBigEndian(int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
