namespace UvfLib.Core.Jwe.Recipients;

/// <summary>Context of a key derived with <see cref="ConcatKdf"/> (RFC 7518, section 4.6.2).</summary>
/// <param name="AlgorithmId">For key agreement with key wrapping the alg of the recipient, otherwise the enc.</param>
/// <param name="PartyUInfo">The decoded header parameter apu; empty if absent.</param>
/// <param name="PartyVInfo">The decoded header parameter apv; empty if absent.</param>
/// <param name="KeyLength">Length of the derived key in bytes, at most 32.</param>
public sealed record ConcatKdfInfo(string AlgorithmId, byte[] PartyUInfo, byte[] PartyVInfo, int KeyLength);
