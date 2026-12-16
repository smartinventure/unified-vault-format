namespace UvfLib.Core.Jwe;

/// <summary>Somebody other than the administrator who can open the vault.</summary>
/// <param name="KeyId">The kid of the recipient.</param>
/// <param name="UserId">The user ID, or null if the kid is not one of ours.</param>
/// <param name="Kind">How the recipient opens the vault.</param>
/// <param name="Fingerprint">
/// Identifies the public key, so that a key that somebody replaced can be noticed: compare it with one that the user
/// determined from the own key file. There are two forms, which differ in length. For a key on P-384, the only kind we
/// create: SHA-256 of the DER SubjectPublicKeyInfo as 64 lowercase hexadecimal digits, the output of
/// <c>openssl pkey -pubin -in key.pem -outform DER | openssl dgst -sha256</c>. For other EC, OKP and RSA keys of other
/// applications: the JWK thumbprint (RFC 7638) with SHA-256 as 43 characters of base64url. Null for passwords, and for
/// public keys that are malformed or of another type.
/// </param>
public sealed record VaultRecipient(string KeyId, string? UserId, VaultRecipientKind Kind, string? Fingerprint);
