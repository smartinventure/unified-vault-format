using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Math;
using UvfLib.Core.Api;
using UvfLib.Core.Common;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// A public key on the curve P-384 as JWK (RFC 7518, section 6.2.1). An instance always holds a point on the curve;
/// with any other point, a key agreement could reveal the private key.
/// </summary>
public sealed class P384Jwk
{
    private const int CoordinateLength = 48;
    private const int PositiveSign = 1;
    private const string KeyTypeMember = "kty";
    private const string KeyType = "EC";
    private const string CurveMember = "crv";
    private const string Curve = "P-384";
    private const string XMember = "x";
    private const string YMember = "y";

    private static readonly X9ECParameters CurveParameters = SecNamedCurves.GetByOid(SecObjectIdentifiers.SecP384r1);

    private readonly byte[] _x;
    private readonly byte[] _y;

    private P384Jwk(byte[] x, byte[] y)
    {
        _x = x;
        _y = y;
    }

    /// <summary>Reads a key from recipientDetails.</summary>
    /// <exception cref="InvalidVaultFileException">It is not a public key on P-384.</exception>
    public static P384Jwk Parse(JsonElement jwk)
        => jwk.ValueKind == JsonValueKind.Object
            ? Parse(JsonObject.Create(jwk)!)
            : throw new InvalidVaultFileException("A jwk is not a JSON object.");

    /// <summary>Reads a key, for instance the ephemeral one (epk) in a header.</summary>
    /// <exception cref="InvalidVaultFileException">It is not a public key on P-384.</exception>
    public static P384Jwk Parse(JsonObject jwk)
    {
        ArgumentNullException.ThrowIfNull(jwk);
        if (TryGetText(jwk, KeyTypeMember) != KeyType || TryGetText(jwk, CurveMember) != Curve)
        {
            throw new InvalidVaultFileException($"A public key is not of type {KeyType} on the curve {Curve}.");
        }

        byte[] x = JsonMembers.GetBytes(jwk, XMember);
        byte[] y = JsonMembers.GetBytes(jwk, YMember);
        return IsOnCurve(x, y)
            ? new P384Jwk(x, y)
            : throw new InvalidVaultFileException($"A public key is not a point on the curve {Curve}.");
    }

    /// <summary>Takes the public key of a key pair or of a public key object.</summary>
    /// <exception cref="ArgumentException">The key is not on P-384.</exception>
    public static P384Jwk FromKey(ECDiffieHellman key)
    {
        ArgumentNullException.ThrowIfNull(key);
        ECPoint point = key.ExportParameters(includePrivateParameters: false).Q;
        return point.X is { } x && point.Y is { } y && IsOnCurve(x, y)
            ? new P384Jwk(x, y)
            : throw new ArgumentException($"The key is not on the curve {Curve}.", nameof(key));
    }

    /// <summary>The key as JWK with the members kty, crv, x and y.</summary>
    public JsonObject ToJson() => new()
    {
        [KeyTypeMember] = KeyType,
        [CurveMember] = Curve,
        [XMember] = Base64Url.Encode(_x),
        [YMember] = Base64Url.Encode(_y),
    };

    /// <summary>The key for a key agreement. The caller disposes it.</summary>
    public ECDiffieHellman ToPublicKey() => ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP384,
        Q = new ECPoint { X = _x, Y = _y },
    });

    /// <summary>Whether the JWK names another key type or curve. False if one of the two is missing or malformed.</summary>
    internal static bool IsOfOtherKind(JsonObject jwk)
        => TryGetText(jwk, KeyTypeMember) is { } keyType
            && TryGetText(jwk, CurveMember) is { } curve
            && (keyType != KeyType || curve != Curve);

    private static string? TryGetText(JsonObject jwk, string name)
        => jwk[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool IsOnCurve(byte[] x, byte[] y)
    {
        if (x.Length != CoordinateLength || y.Length != CoordinateLength)
        {
            return false;
        }

        try
        {
            CurveParameters.Curve.ValidatePoint(new BigInteger(PositiveSign, x), new BigInteger(PositiveSign, y));
            return true;
        }
        catch (ArgumentException)
        {
            return false; // a coordinate is not below the prime, or the equation of the curve doesn't hold
        }
    }
}
