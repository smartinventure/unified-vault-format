using System.Text;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>The kid values of our recipients, and the rules for the user IDs in them.</summary>
internal static class VaultKeyIds
{
    public const string Admin = UvfSpec.VendorPrefix + "admin";
    public const string PasswordUserPrefix = UvfSpec.VendorPrefix + "user.";
    public const string PublicKeyUserPrefix = UvfSpec.VendorPrefix + "pubkey.";

    private const int MaxUserIdLength = 128;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool IsOurs(string keyId) => keyId.StartsWith(UvfSpec.VendorPrefix, StringComparison.Ordinal);

    /// <summary>The user ID in Normalization Form C.</summary>
    /// <exception cref="ArgumentException">The ID is empty, too long, not valid Unicode or contains control characters.</exception>
    /// <exception cref="PlatformNotSupportedException">The ID is not ASCII, and .NET runs without ICU.</exception>
    public static string NormalizeUserId(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        return TryNormalize(userId)
            ?? throw new ArgumentException(
                $"A user ID has 1 to {MaxUserIdLength} bytes in UTF-8 and contains no control characters.", nameof(userId));
    }

    /// <summary>The user ID in one of our kid values, or null if it is another kid or the ID breaks the rules.</summary>
    public static string? TryGetUserId(string keyId)
    {
        string? prefix = new[] { PasswordUserPrefix, PublicKeyUserPrefix }
            .FirstOrDefault(candidate => keyId.StartsWith(candidate, StringComparison.Ordinal));
        if (prefix is null)
        {
            return null;
        }

        string userId = keyId[prefix.Length..];
        return TryNormalize(userId) == userId ? userId : null;
    }

    /// <summary>Whether a name given by the caller, a kid or a user ID, means the recipient with this kid.</summary>
    public static bool IsNamedBy(string keyId, string name)
        => keyId == name || (TryGetUserId(keyId) is { } userId && userId == TryNormalize(name));

    private static string? TryNormalize(string userId)
    {
        if (!Ascii.IsValid(userId))
        {
            UvfName.EnsureNormalizationAvailable();
        }

        try
        {
            string normalized = userId.Normalize(NormalizationForm.FormC);
            return StrictUtf8.GetByteCount(normalized) is > 0 and <= MaxUserIdLength && !normalized.Any(char.IsControl)
                ? normalized
                : null;
        }
        catch (ArgumentException)
        {
            return null; // not valid Unicode
        }
    }
}
