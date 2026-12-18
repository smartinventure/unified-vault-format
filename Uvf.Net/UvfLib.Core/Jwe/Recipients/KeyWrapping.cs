using System.Security.Cryptography;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>AES-256 key wrap (RFC 3394) of 256-bit keys.</summary>
internal static class KeyWrapping
{
    public const int KeyLength = 32;
    public const int WrappedKeyLength = KeyLength + 8;

    public static byte[] Wrap(byte[] keyEncryptionKey, byte[] key)
    {
        EnsureLength(keyEncryptionKey, nameof(keyEncryptionKey));
        EnsureLength(key, nameof(key));
        return Common.AesKeyWrap.Wrap(keyEncryptionKey, key);
    }

    /// <summary>Returns null if the key was not wrapped with this key encryption key.</summary>
    /// <exception cref="InvalidVaultFileException">The wrapped key does not have the right length.</exception>
    public static byte[]? TryUnwrap(byte[] keyEncryptionKey, byte[] wrappedKey)
    {
        EnsureLength(keyEncryptionKey, nameof(keyEncryptionKey));
        EnsureWrappedKeyLength(wrappedKey);
        try
        {
            return Common.AesKeyWrap.Unwrap(keyEncryptionKey, wrappedKey);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Checks the length of the wrapped content encryption key, which needs no key derivation.</summary>
    /// <exception cref="InvalidVaultFileException">The wrapped key does not have the right length.</exception>
    public static void EnsureWrappedKeyLength(byte[] wrappedKey)
    {
        if (wrappedKey.Length != WrappedKeyLength)
        {
            throw new InvalidVaultFileException($"A wrapped key does not have {WrappedKeyLength} bytes.");
        }
    }

    private static void EnsureLength(byte[] key, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(key, parameterName);
        if (key.Length != KeyLength)
        {
            throw new ArgumentException($"The key has {KeyLength} bytes.", parameterName);
        }
    }
}
