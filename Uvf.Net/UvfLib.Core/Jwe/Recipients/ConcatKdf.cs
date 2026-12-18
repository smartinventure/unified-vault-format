using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace UvfLib.Core.Jwe.Recipients;

/// <summary>
/// ECDH followed by the Concat KDF with SHA-256, as used by ECDH-ES (RFC 7518, section 4.6.2). One round is enough for
/// keys up to 256 bits: SHA-256(round = 1 || Z || OtherInfo).
/// </summary>
public static class ConcatKdf
{
    private const int BitsPerByte = 8;

    private static readonly byte[] FirstRound = ToBigEndian(1);

    /// <summary>Derives the shared key. The caller wipes it.</summary>
    public static byte[] DeriveKey(ECDiffieHellman privateKey, ECDiffieHellman publicKey, ConcatKdfInfo info)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        ArgumentNullException.ThrowIfNull(publicKey);
        ArgumentNullException.ThrowIfNull(info);
        if (info.KeyLength is < 1 or > SHA256.HashSizeInBytes)
        {
            throw new ArgumentException($"The key has at most {SHA256.HashSizeInBytes} bytes.", nameof(info));
        }

        // Hashes the agreed secret without handing it out.
        using ECDiffieHellmanPublicKey peer = publicKey.PublicKey;
        byte[] digest = privateKey.DeriveKeyFromHash(peer, HashAlgorithmName.SHA256, FirstRound, OtherInfo(info));
        if (info.KeyLength == digest.Length)
        {
            return digest;
        }

        byte[] key = digest[..info.KeyLength];
        CryptographicOperations.ZeroMemory(digest);
        return key;
    }

    private static byte[] OtherInfo(ConcatKdfInfo info)
    {
        byte[] algorithmId = Encoding.ASCII.GetBytes(info.AlgorithmId);
        return ToBigEndian(algorithmId.Length).Concat(algorithmId)
            .Concat(ToBigEndian(info.PartyUInfo.Length)).Concat(info.PartyUInfo)
            .Concat(ToBigEndian(info.PartyVInfo.Length)).Concat(info.PartyVInfo)
            .Concat(ToBigEndian(info.KeyLength * BitsPerByte))
            .ToArray();
    }

    private static byte[] ToBigEndian(int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
