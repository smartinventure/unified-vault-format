using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Turns passwords into bytes. The caller wipes the results.</summary>
internal static class PasswordEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>UTF-8 of the password as it was typed.</summary>
    /// <exception cref="InvalidPassphraseException">The password is not valid Unicode.</exception>
    public static byte[] ToUtf8(ReadOnlySpan<char> password)
    {
        try
        {
            byte[] bytes = new byte[StrictUtf8.GetByteCount(password)];
            StrictUtf8.GetBytes(password, bytes);
            return bytes;
        }
        catch (EncoderFallbackException)
        {
            // Not passed on as the inner exception: its message quotes a character of the password.
            throw new InvalidPassphraseException("The password is not valid Unicode.");
        }
    }

    /// <summary>
    /// UTF-8 of the password in Normalization Form C, so that it doesn't matter on which system it is typed.
    /// </summary>
    /// <exception cref="InvalidPassphraseException">The password is not valid Unicode.</exception>
    /// <exception cref="PlatformNotSupportedException">The password is not ASCII, and .NET runs without ICU.</exception>
    public static byte[] ToNormalizedUtf8(ReadOnlySpan<char> password)
    {
        if (Ascii.IsValid(password))
        {
            return ToUtf8(password);
        }

        UvfName.EnsureNormalizationAvailable();
        CryptographicOperations.ZeroMemory(ToUtf8(password)); // only to find unpaired surrogates

        // .NET 8 normalizes only strings. These two can't be wiped and stay in memory until they are collected.
        return ToUtf8(new string(password).Normalize(NormalizationForm.FormC));
    }
}
