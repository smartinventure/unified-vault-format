using System.Text;
using UvfLib.Core.Api;

namespace UvfLib.Core.Uvf;

/// <summary>
/// The bytes of a symlink target: UTF-8, in NFC when written. A target is not a name, so any characters are allowed, and
/// what is stored is returned as it is. No message contains the target.
/// </summary>
public static class UvfSymlinkTarget
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <exception cref="InvalidNameException">The target is not valid Unicode.</exception>
    public static byte[] ToCleartextBytes(string target)
    {
        string normalized = UvfName.Normalize(target);
        try
        {
            return StrictUtf8.GetBytes(normalized);
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidNameException("The symlink target is not valid Unicode.");
        }
    }

    /// <exception cref="InvalidCiphertextException">The bytes are not UTF-8.</exception>
    public static string FromCleartextBytes(byte[] cleartext)
    {
        try
        {
            return StrictUtf8.GetString(cleartext);
        }
        catch (DecoderFallbackException)
        {
            // Not passed on as the inner exception: its message quotes bytes of the target.
            throw new InvalidCiphertextException("The symlink target is not valid UTF-8.");
        }
    }
}
