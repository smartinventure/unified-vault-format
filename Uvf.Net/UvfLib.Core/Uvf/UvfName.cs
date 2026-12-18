using System.Runtime.InteropServices;
using System.Text;
using UvfLib.Core.Api;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Uvf;

/// <summary>
/// The rules for cleartext names and for their encoded ciphertext (implementation-notes.md, "File Names", and
/// file-name-encryption/AES-SIV-512-B64URL.md). No message contains a cleartext name.
/// </summary>
public static class UvfName
{
    private const string ComposedSample = "\u00E9";
    private const string DecomposedSample = "e\u0301";
    private const int Base64GroupLength = 4;
    private const int BytesPerBase64Group = 3;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Only '/' and NUL on Unix; on Windows also '\', ':', wildcards and control characters.
    private static readonly char[] CharactersInvalidHere = Path.GetInvalidFileNameChars();

    /// <summary>Returns the name in Normalization Form C, the form that is encrypted.</summary>
    /// <exception cref="InvalidNameException">The name is not valid Unicode.</exception>
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            throw InvalidUnicode();
        }
    }

    /// <summary>Checks that a name may be used as the name of a file, directory or symlink on this computer.</summary>
    /// <exception cref="InvalidNameException">The name is not allowed.</exception>
    public static void EnsureValid(string decryptedName)
    {
        ArgumentNullException.ThrowIfNull(decryptedName);
        if (decryptedName.Length == 0)
        {
            throw new InvalidNameException("The name is empty.");
        }

        if (decryptedName is "." or "..")
        {
            throw new InvalidNameException("The name is a relative path component.");
        }

        if (decryptedName.AsSpan().IndexOfAny('/', '\0') >= 0)
        {
            throw new InvalidNameException("The name contains '/' or NUL.");
        }

        if (decryptedName.IndexOfAny(CharactersInvalidHere) >= 0)
        {
            throw new InvalidNameException("The name contains a character that is not allowed on this file system.");
        }

        if (!IsNormalized(decryptedName))
        {
            throw new InvalidNameException("The name is not in Unicode Normalization Form C.");
        }
    }

    /// <summary>
    /// Decodes unpadded base64url and accepts only the one canonical form: no padding, no characters outside the
    /// alphabet, no non-zero trailing bits.
    /// </summary>
    /// <exception cref="FormatException">The text is not canonical.</exception>
    public static byte[] DecodeCanonicalBase64Url(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return DecodeCanonicalBase64Url(text.AsSpan());
    }

    /// <summary>Like <see cref="DecodeCanonicalBase64Url(string)"/>, for text held in a buffer the caller wipes.</summary>
    /// <exception cref="FormatException">The text is not canonical.</exception>
    public static byte[] DecodeCanonicalBase64Url(ReadOnlySpan<char> text)
    {
        int paddedLength = (text.Length + Base64GroupLength - 1) / Base64GroupLength * Base64GroupLength;

        // The text can be a secret, so there are no strings here, and the buffers are wiped.
        char[] standard = new char[paddedLength];
        char[] encodedAgain = new char[paddedLength];
        byte[] decoded = new byte[text.Length * BytesPerBase64Group / Base64GroupLength];
        bool isCanonical = false;
        try
        {
            ToStandardBase64(text, standard);

            // The decoder ignores non-zero trailing bits. Encoding again shows them.
            isCanonical = Convert.TryFromBase64Chars(standard, decoded, out int decodedLength)
                && decodedLength == decoded.Length
                && Convert.TryToBase64Chars(decoded, encodedAgain, out _)
                && encodedAgain.AsSpan().SequenceEqual(standard);
            return isCanonical ? decoded : throw NotCanonical();
        }
        finally
        {
            ZeroingOperations.ZeroMemory(MemoryMarshal.AsBytes(standard.AsSpan()));
            ZeroingOperations.ZeroMemory(MemoryMarshal.AsBytes(encodedAgain.AsSpan()));
            if (!isCanonical)
            {
                ZeroingOperations.ZeroMemory(decoded);
            }
        }
    }

    /// <summary>
    /// Checks that this process can normalize names. Without ICU (invariant globalization), .NET returns every name
    /// unchanged and reports it as normalized, so wrong names would be written.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">Unicode normalization does not work.</exception>
    public static void EnsureNormalizationAvailable()
    {
        if (!string.Equals(DecomposedSample.Normalize(NormalizationForm.FormC), ComposedSample, StringComparison.Ordinal))
        {
            throw new PlatformNotSupportedException(
                "UVF vaults need Unicode normalization, which .NET only offers with the ICU libraries. " +
                "Install ICU (libicu) and do not enable invariant globalization.");
        }
    }

    /// <summary>The bytes to encrypt for a name: normalized, checked and encoded as UTF-8.</summary>
    /// <exception cref="InvalidNameException">The name is not allowed.</exception>
    internal static byte[] ToCleartextBytes(string name)
    {
        string normalized = Normalize(name);
        EnsureValid(normalized);
        return StrictUtf8.GetBytes(normalized);
    }

    /// <summary>The name in decrypted bytes, checked.</summary>
    /// <exception cref="InvalidNameException">The bytes are not UTF-8, or the name is not allowed.</exception>
    internal static string FromCleartextBytes(byte[] cleartext)
    {
        string name;
        try
        {
            name = StrictUtf8.GetString(cleartext);
        }
        catch (DecoderFallbackException)
        {
            // Not passed on as the inner exception: its message quotes bytes of the name.
            throw new InvalidNameException("The name is not valid UTF-8.");
        }

        EnsureValid(name);
        return name;
    }

    // Translates the alphabet and adds the padding. Padding in the text itself is not allowed.
    private static void ToStandardBase64(ReadOnlySpan<char> text, Span<char> standard)
    {
        standard.Fill('=');
        for (int i = 0; i < text.Length; i++)
        {
            standard[i] = text[i] switch
            {
                '-' => '+',
                '_' => '/',
                char c when char.IsAsciiLetterOrDigit(c) => c,
                _ => throw NotCanonical(),
            };
        }
    }

    private static FormatException NotCanonical() => new("The text is not canonical unpadded base64url.");

    private static bool IsNormalized(string name)
    {
        try
        {
            // Finds unpaired surrogates, also where normalization itself does not look for them.
            StrictUtf8.GetByteCount(name);
            return name.IsNormalized(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            throw InvalidUnicode();
        }
    }

    private static InvalidNameException InvalidUnicode() => new("The name is not valid Unicode.");
}
