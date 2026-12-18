using System.Text.Json;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// What the recipientDetails of a named password user hold besides the algorithm: the parameters from which the user's
/// KEK was derived, and that KEK wrapped with the <see cref="UserKekEscrow"/>, which binds it to these parameters and to
/// the kid of the entry. The user's unprotected header is an ordinary PBES2 one and contains none of this.
/// </summary>
public sealed class PasswordUserDetails
{
    /// <summary>The vendor-specific member of the recipientDetails entry.</summary>
    public const string MemberName = UvfSpec.VendorPrefix + "password";

    private const string WrappedKekMember = "wrappedKek";

    private readonly byte[] _wrappedKek;

    /// <summary>Creates the details of a user.</summary>
    public PasswordUserDetails(Pbes2Parameters parameters, byte[] wrappedKek)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(wrappedKek);
        if (wrappedKek.Length != KeyWrapping.WrappedKeyLength)
        {
            throw new ArgumentException($"A wrapped key has {KeyWrapping.WrappedKeyLength} bytes.", nameof(wrappedKek));
        }

        Parameters = parameters;
        _wrappedKek = (byte[])wrappedKek.Clone();
    }

    /// <summary>The committed salt and iteration count.</summary>
    public Pbes2Parameters Parameters { get; }

    /// <summary>A copy of the wrapped KEK.</summary>
    public byte[] WrappedKek => (byte[])_wrappedKek.Clone();

    /// <summary>
    /// Reads the details. Returns null if they are absent or unusable: the user's KEK is not available then, but that
    /// is no reason not to unlock the vault.
    /// </summary>
    public static PasswordUserDetails? TryRead(RecipientDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (details.Alg != KeyAlgorithm.Pbes2
            || !details.Other.TryGetValue(MemberName, out JsonElement member)
            || member.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            JsonObject members = JsonObject.Create(member)!;
            byte[] wrappedKek = JsonMembers.GetBytes(members, WrappedKekMember);
            return wrappedKek.Length == KeyWrapping.WrappedKeyLength
                ? new PasswordUserDetails(Pbes2Parameters.Read(members), wrappedKek)
                : null;
        }
        catch (InvalidVaultFileException)
        {
            return null;
        }
    }

    /// <summary>Stores the details in a recipientDetails entry and leaves its other members alone.</summary>
    public void WriteTo(RecipientDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        var members = new JsonObject();
        Parameters.WriteTo(members);
        members[WrappedKekMember] = Base64Url.Encode(_wrappedKek);
        details.Other[MemberName] = StrictJson.ToElement(members);
    }
}
