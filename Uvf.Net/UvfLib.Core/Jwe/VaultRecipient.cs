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
public sealed record VaultRecipient(string KeyId, string? UserId, VaultRecipientKind Kind, string? Fingerprint)
{
    /// <summary>
    /// The name of the administrator in a list of users. No user can have it as user ID (in any case), so nobody else can
    /// be listed under it.
    /// </summary>
    public const string AdminName = "admin";

    /// <summary>
    /// What <see cref="Name"/> puts before the kid of a recipient that it can't name by user ID. No user ID starts with it (in any
    /// case), so such a name can't be taken for a user's.
    /// </summary>
    public const string KeyIdNamePrefix = "kid:";

    /// <summary>
    /// Whether another recipient of the vault file has the same <see cref="UserId"/>: one opens the vault with a password,
    /// the other one with a key pair. This library never adds the second one, so somebody may have added it to hide behind
    /// the name of the first.
    /// </summary>
    public bool IsUserIdShared { get; init; }

    /// <summary>
    /// The name under which to list the recipient: the user ID, or <see cref="KeyIdNamePrefix"/> and the kid for a
    /// recipient that another application added, whose kid holds no valid user ID, or whose user ID another one has too
    /// (<see cref="IsUserIdShared"/>). Control characters and backslashes in the kid are written as <c>\uXXXX</c>.
    /// Different recipients of a file never have the same name, and none is <see cref="AdminName"/>.
    /// </summary>
    public string Name => UserId is not null && !IsUserIdShared ? UserId : KeyIdName;

    /// <summary>
    /// The form of <see cref="Name"/> that names the recipient by its kid, also if it is listed by user ID. It never
    /// changes, while <see cref="Name"/> can once another recipient is added or removed.
    /// </summary>
    public string KeyIdName => KeyIdNamePrefix + Escape(KeyId);

    /// <summary>
    /// The <see cref="Fingerprint"/> that a user with this public key has, computed from the user's own key, for comparing
    /// it with the one in the list of users.
    /// </summary>
    /// <param name="subjectPublicKeyInfo">The public key on P-384 in DER, as <c>VaultManager.GenerateUserKeyPair</c> returns it.</param>
    /// <returns>64 lowercase hexadecimal digits.</returns>
    /// <exception cref="ArgumentException">This is no public key on P-384.</exception>
    public static string FingerprintOf(byte[] subjectPublicKeyInfo) => Recipients.PublicKeyFingerprint.OfPublicKeyInfo(subjectPublicKeyInfo);

    // Anybody who can open the vault can choose a kid. In C, the name would end at a NUL.
    private static string Escape(string keyId)
        => string.Concat(keyId.Select(c => char.IsControl(c) || c == '\\' ? $"\\u{(int)c:X4}" : c.ToString()));
}
