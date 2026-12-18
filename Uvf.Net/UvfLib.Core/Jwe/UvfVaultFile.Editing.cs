using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe.Recipients;

namespace UvfLib.Core.Jwe;

/// <content>Changes to the users and passwords. They take effect with the next <see cref="Save"/>.</content>
public sealed partial class UvfVaultFile
{
    // The recipientDetails of the next file, by kid. What is still missing for new passwords is in the fields below.
    private Dictionary<string, RecipientDetails> _details;
    private readonly Dictionary<string, PasswordUserKey> _newUserKeys = new(StringComparer.Ordinal);

    // Set if the admin password was changed or, for a new vault, set.
    private AdminSession? _pendingAdmin;
    private bool _isSeedPending;

    /// <summary>
    /// Everybody except the administrator who can open the file after the next save, including recipients that other
    /// applications added, and a public key that somebody put in the administrator's place. In a file of another
    /// application, opened with a user's key, the administrator is not known and is listed as well.
    /// </summary>
    public IReadOnlyList<VaultRecipient> Users
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            VaultRecipient[] users = _details
                .Where(entry => entry.Key != _adminKeyId || entry.Value.Jwk is not null)
                .Select(entry => Describe(entry.Key, entry.Value))
                .ToArray();
            HashSet<string> shared = users
                .Where(user => user.UserId is not null)
                .GroupBy(user => user.UserId!, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);
            return users
                .Select(user => user.UserId is not null && shared.Contains(user.UserId) ? user with { IsUserIdShared = true } : user)
                .ToArray();
        }
    }

    /// <summary>
    /// Adds a user with a password. Every application that supports PBES2-HS512+A256KW can open the vault with it.
    /// </summary>
    /// <param name="userId">
    /// 1 to 128 bytes in UTF-8, without control characters. It is normalized to NFC. It is stored unencrypted in the vault
    /// file, so anyone who can read the file can read it: use a random, opaque ID (for example a UUID) instead of a name
    /// or e-mail address, and keep the display name that belongs to it somewhere protected.
    /// </param>
    /// <param name="password">The password, which still belongs to the caller.</param>
    /// <exception cref="ArgumentException">The user ID is not allowed.</exception>
    /// <exception cref="InvalidOperationException">A user with this ID exists, or the file is full.</exception>
    public void AddPasswordUser(string userId, char[] password)
    {
        ArgumentNullException.ThrowIfNull(password);
        string keyId = VaultKeyIds.PasswordUserPrefix + PrepareNewUser(userId);
        SetUserPassword(keyId, password);
        _details[keyId] = PasswordRecipient.CreateDetails();
    }

    /// <summary>Adds a user with a key pair on the curve P-384.</summary>
    /// <param name="userId">
    /// 1 to 128 bytes in UTF-8, without control characters. It is normalized to NFC. It is stored unencrypted in the vault
    /// file, so anyone who can read the file can read it: use a random, opaque ID (for example a UUID) instead of a name
    /// or e-mail address, and keep the display name that belongs to it somewhere protected.
    /// </param>
    /// <param name="spki">The public key as SubjectPublicKeyInfo.</param>
    /// <exception cref="ArgumentException">The user ID is not allowed, or the key is not a public key on P-384.</exception>
    /// <exception cref="InvalidOperationException">A user with this ID exists, or the file is full.</exception>
    public void AddPublicKeyUser(string userId, byte[] spki)
    {
        ArgumentNullException.ThrowIfNull(spki);
        string keyId = VaultKeyIds.PublicKeyUserPrefix + PrepareNewUser(userId);
        _details[keyId] = EcdhRecipient.CreateDetails(ImportPublicKey(spki));
    }

    /// <summary>
    /// Removes a user and adds a seed, so that the user can't read what is created from then on. What existed before
    /// stays readable for somebody who kept a copy of the old file. If two recipients have this user ID
    /// (<see cref="VaultRecipient.IsUserIdShared"/>), both are removed; <see cref="RemoveRecipient"/> removes one.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no such user.</exception>
    public void RemoveUser(string userId)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        string normalized = VaultKeyIds.NormalizeUserId(userId);

        // Normally there is one. A recipient could have added the other kind, to stay when this user is removed.
        string[] keyIds = KeyIdsOf(normalized).Where(_details.ContainsKey).ToArray();
        if (keyIds.Length == 0)
        {
            throw UserNotFound(normalized);
        }

        foreach (string keyId in keyIds)
        {
            Remove(keyId);
        }
    }

    /// <summary>
    /// Like <see cref="RemoveUser"/>, for any recipient in <see cref="Users"/>, also those of other applications.
    /// </summary>
    /// <param name="keyId">The kid of the recipient.</param>
    /// <exception cref="KeyNotFoundException">There is no such recipient.</exception>
    /// <exception cref="InvalidOperationException">It is the administrator.</exception>
    public void RemoveRecipient(string keyId)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(keyId);
        if (keyId == _adminKeyId)
        {
            throw new InvalidOperationException("The administrator can't be removed.");
        }

        if (!_details.ContainsKey(keyId))
        {
            throw new KeyNotFoundException($"The vault file has no recipient '{keyId}'.");
        }

        Remove(keyId);
    }

    /// <summary>Sets a new password for a password user and adds a seed.</summary>
    /// <exception cref="KeyNotFoundException">There is no such password user.</exception>
    public void ChangeUserPassword(string userId, char[] newPassword)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(newPassword);
        string normalized = VaultKeyIds.NormalizeUserId(userId);
        string keyId = VaultKeyIds.PasswordUserPrefix + normalized;
        if (!_details.TryGetValue(keyId, out RecipientDetails? details))
        {
            throw UserNotFound(normalized);
        }

        SetUserPassword(keyId, newPassword);
        details.Alg = KeyAlgorithm.Pbes2; // differs only if somebody altered the entry
        details.Jwk = null;
        RequireSeedFor(keyId);
    }

    /// <summary>
    /// Changes the admin password and adds a seed. All users keep their access. This is for routine changes: whoever
    /// held the old password can have copied the keys of the password users, and can open later files with them. If that
    /// is possible, use <see cref="ReplaceCompromisedAdminPassword"/>. Save with the new password afterwards.
    /// </summary>
    /// <param name="currentPassword">The password that is valid now, needed to take over the password users.</param>
    /// <param name="newPassword">The new password.</param>
    /// <exception cref="InvalidCredentialException">The current password is wrong.</exception>
    public void ChangeAdminPassword(char[] currentPassword, char[] newPassword)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(currentPassword);
        ArgumentNullException.ThrowIfNull(newPassword);
        using var current = new PasswordKey(currentPassword);
        using var next = new PasswordKey(newPassword);
        AdminSession admin = EnterAdmin(current);
        try
        {
            admin.SetPassword(next);
            _pendingAdmin = admin;
            SettleAdmin(admin);
        }
        finally
        {
            DisposeUnlessPending(admin);
        }

        RequireSeedFor(admin.KeyId);
    }

    /// <summary>
    /// Changes an admin password that somebody else may know, adds a seed and removes all password users, also those
    /// added since the last save. Add them again with new passwords; with the old ones the attacker could get in again.
    /// Users with key pairs stay. Save with the new password afterwards.
    /// </summary>
    /// <param name="currentPassword">The compromised password.</param>
    /// <param name="newPassword">The new password.</param>
    /// <exception cref="InvalidCredentialException">The current password is wrong.</exception>
    public void ReplaceCompromisedAdminPassword(char[] currentPassword, char[] newPassword)
    {
        ChangeAdminPassword(currentPassword, newPassword);
        foreach (string keyId in _details.Keys.Where(IsPasswordUser).ToArray())
        {
            Remove(keyId);
        }
    }

    /// <summary>Adds a seed for everything that is created from then on.</summary>
    /// <remarks>
    /// Every recipient can write a payload in which <see cref="UvfPayload.LatestSeed"/> names an older seed, for instance
    /// one that a removed user knows. Pins don't detect that, and a save without a new seed keeps it. This method repairs
    /// it, like every other change that adds a seed.
    /// </remarks>
    public void RotateSeed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        _isSeedPending = true;
    }

    private static VaultRecipient Describe(string keyId, RecipientDetails details)
    {
        string? userId = VaultKeyIds.TryGetUserId(keyId);
        VaultRecipientKind kind = details.Alg switch
        {
            KeyAlgorithm.Pbes2 when userId is not null && IsPasswordUserKeyId(keyId) => VaultRecipientKind.Password,
            KeyAlgorithm.EcdhEs when userId is not null && !IsPasswordUserKeyId(keyId) => VaultRecipientKind.PublicKey,
            _ => VaultRecipientKind.Foreign,
        };
        return new VaultRecipient(keyId, userId, kind, PublicKeyFingerprint.TryCreate(details.Jwk));
    }

    private static P384Jwk ImportPublicKey(byte[] spki)
    {
        try
        {
            using ECDiffieHellman key = EcdhKeyMaterial.ImportPublicKey(spki);
            return P384Jwk.FromKey(key);
        }
        catch (CryptographicException)
        {
            throw new ArgumentException("The public key is not a valid SubjectPublicKeyInfo.", nameof(spki));
        }
    }

    private static Dictionary<string, RecipientDetails> CopyDetails(UvfPayload payload)
        => payload.RecipientDetails.ToDictionary(entry => entry.Key, entry => entry.Value.Clone(), StringComparer.Ordinal);

    private static bool IsPasswordUserKeyId(string keyId)
        => keyId.StartsWith(VaultKeyIds.PasswordUserPrefix, StringComparison.Ordinal);

    private static string[] KeyIdsOf(string userId)
        => new[] { VaultKeyIds.PasswordUserPrefix + userId, VaultKeyIds.PublicKeyUserPrefix + userId };

    private static KeyNotFoundException UserNotFound(string userId) => new($"The vault file has no user '{userId}' of this kind.");

    // Also finds entries under another kid that contain a key of the escrow.
    private bool IsPasswordUser(string keyId)
        => IsPasswordUserKeyId(keyId)
            || (keyId != _adminKeyId && _details[keyId].Other.ContainsKey(PasswordUserDetails.MemberName));

    private string PrepareNewUser(string userId)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        string normalized = VaultKeyIds.NormalizeUserId(userId);
        if (KeyIdsOf(normalized).Any(_details.ContainsKey))
        {
            throw new InvalidOperationException($"The user '{normalized}' already exists.");
        }

        return _details.Count < JweFile.MaxRecipients
            ? normalized
            : throw new InvalidOperationException($"The vault file already has {JweFile.MaxRecipients} recipients.");
    }

    private void SetUserPassword(string keyId, char[] password)
    {
        using var key = new PasswordKey(password);
        PasswordUserKey userKey = PasswordUserKey.CreateNew(key, UserIterations());
        ForgetUserKey(keyId);
        _newUserKeys[keyId] = userKey;
    }

    // As many as for the administrator, if that is PBES2 too and the cost is proven.
    private int UserIterations()
        => _adminCost is { Method: KeyDerivationMethod.PBKDF2_HMAC_SHA512 } cost
            ? cost.Pbkdf2Iterations
            : Pbes2Parameters.DefaultIterations;

    private void Remove(string keyId)
    {
        _details.Remove(keyId);
        ForgetUserKey(keyId);
        RequireSeedFor(keyId);
    }

    private void ForgetUserKey(string keyId)
    {
        if (_newUserKeys.Remove(keyId, out PasswordUserKey? key))
        {
            key.Dispose();
        }
    }

    // Somebody who was in no written file knows no seed.
    private void RequireSeedFor(string keyId)
        => _isSeedPending |= _file is not null && _payload!.RecipientDetails.ContainsKey(keyId);
}
