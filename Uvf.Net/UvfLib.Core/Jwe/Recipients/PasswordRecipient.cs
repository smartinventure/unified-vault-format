using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// Password recipients with the standard algorithm PBES2-HS512+A256KW (RFC 7518, section 4.8). Every application that
/// supports it can open them with nothing but the password.
/// </summary>
public static class PasswordRecipient
{
    private const byte SaltSeparator = 0;

    /// <summary>Derives the key encryption key from a password in UTF-8. The caller wipes the result.</summary>
    public static byte[] DeriveKek(ReadOnlySpan<byte> password, Pbes2Parameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        byte[] salt = Encoding.ASCII.GetBytes(KeyAlgorithm.Pbes2).Append(SaltSeparator).Concat(parameters.Salt).ToArray();
        byte[] kek = new byte[KeyWrapping.KeyLength];
        Rfc2898DeriveBytes.Pbkdf2(password, salt, kek, parameters.Iterations, HashAlgorithmName.SHA512);
        return kek;
    }

    /// <summary>
    /// Creates the recipient for a key encryption key derived with exactly these parameters. They must come from
    /// <see cref="Pbes2Parameters.CreateNew"/> or from the encrypted payload, never from an unprotected header.
    /// </summary>
    public static JweRecipientEntry Wrap(string keyId, Pbes2Parameters parameters, byte[] kek, byte[] cek)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(parameters);
        var header = new JsonObject
        {
            [JweRecipientEntry.AlgorithmMember] = KeyAlgorithm.Pbes2,
            [JweRecipientEntry.KeyIdMember] = keyId,
        };
        parameters.WriteTo(header);
        return new JweRecipientEntry(header, KeyWrapping.Wrap(kek, cek));
    }

    /// <summary>The recipientDetails of such a recipient.</summary>
    public static RecipientDetails CreateDetails() => new() { Alg = KeyAlgorithm.Pbes2 };

    internal static bool Matches(JweRecipientEntry entry) => entry.Algorithm == KeyAlgorithm.Pbes2;

    /// <exception cref="InvalidVaultFileException">It is a recipient of this kind, and its parameters are unusable.</exception>
    internal static void EnsureParametersInBounds(JweRecipientEntry entry)
    {
        if (Matches(entry))
        {
            _ = Pbes2Parameters.Read(entry.Members);
        }
    }
}
