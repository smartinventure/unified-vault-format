using UvfLib.Core.Api;
using UvfLib.Core.Jwe.Recipients;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// What proving the admin password gives: access to the keys of the password users in the file that was read, and the
/// key under which the next file is written. Dispose it to wipe both.
/// </summary>
internal sealed class AdminSession : IDisposable
{
    /// <summary>The kid of the administrator.</summary>
    public required string KeyId { get; init; }

    /// <summary>The escrow of the file that was read. It belongs to this object. Null for a new vault.</summary>
    public required UserKekEscrow? Escrow { get; init; }

    /// <summary>The cost for deriving the administrator's next key, proven by the entry that was opened.</summary>
    public required KeyDerivationParameters Cost { get; init; }

    /// <summary>The kids of all other entries that the administrator's key opens as well.</summary>
    public IReadOnlyList<string> CopiedKeyIds { get; private init; } = Array.Empty<string>();

    /// <summary>The administrator's key for the next file, once <see cref="SetPassword"/> was called.</summary>
    public AdminKey? NextKey { get; private set; }

    /// <summary>
    /// The kid of the administrator, as far as it is known without the password: ours, or in a file of another
    /// application the one that was opened, unless it belongs to a user.
    /// </summary>
    public static string? FindAdminKeyId(UvfPayload payload, string openedKeyId)
    {
        if (payload.RecipientDetails.ContainsKey(VaultKeyIds.Admin))
        {
            return VaultKeyIds.Admin;
        }

        return CanBeAdmin(openedKeyId, payload) ? openedKeyId : null;
    }

    /// <summary>
    /// Proves the admin password of a validated file. If <paramref name="adminKeyId"/> is null, the password decides
    /// which recipient is the administrator. <paramref name="minIterations"/> is the default cost for PBES2.
    /// </summary>
    /// <exception cref="InvalidCredentialException">It is not the admin password.</exception>
    /// <exception cref="InvalidVaultFileException">The administrator's entry is malformed or does not belong to this file.</exception>
    public static AdminSession Unlock(
        JweFile file,
        UvfPayload payload,
        string? adminKeyId,
        PasswordKey password,
        int minIterations)
    {
        JweRecipientEntry entry = FindEntry(file, payload, adminKeyId, password);
        byte[]? kek = null;
        byte[]? cek = null;
        try
        {
            cek = password.TryUnwrap(entry, out kek)
                ?? throw new InvalidCredentialException("This is not the admin password of the vault file.");

            // An entry from an older file could bring back an admin password that was replaced.
            ZeroingOperations.ZeroMemory(file.Decrypt(cek));
            return new AdminSession
            {
                KeyId = entry.KeyId,
                Escrow = new UserKekEscrow(kek),
                Cost = AdminKeyCost.ReadProven(payload.RecipientDetails[entry.KeyId], entry, minIterations),
                CopiedKeyIds = FindCopies(file, entry, kek!),
            };
        }
        finally
        {
            ZeroingOperations.ZeroMemory(cek);
            ZeroingOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Sets the admin password for the next file and derives its key.</summary>
    public void SetPassword(PasswordKey password)
    {
        var key = new AdminKey(password, Cost);
        NextKey?.Dispose();
        NextKey = key;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Escrow?.Dispose();
        NextKey?.Dispose();
    }

    private static JweRecipientEntry FindEntry(JweFile file, UvfPayload payload, string? adminKeyId, PasswordKey password)
    {
        JweRecipientEntry[] candidates = file.Recipients
            .Where(entry => (adminKeyId is null || entry.KeyId == adminKeyId) && CanBeAdmin(entry.KeyId, payload))
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new InvalidVaultFileException("The vault file has no entry that can be the administrator's.");
        }

        if (candidates.Length == 1)
        {
            return candidates[0];
        }

        JweRecipientEntry found = RecipientSearch.Find(candidates, password, RecipientSearchLimits.Default, out byte[] cek);
        ZeroingOperations.ZeroMemory(cek);
        return found;
    }

    // Every recipient can write the payload. Whatever somebody adds to our own admin entry must not shut the
    // administrator out. Without that entry, those of our users are never taken for it.
    private static bool CanBeAdmin(string keyId, UvfPayload payload)
    {
        RecipientDetails details = payload.RecipientDetails[keyId];
        return KeyAlgorithm.KindOf(details.Alg) == KeyAlgorithmKind.Symmetric
            && (keyId == VaultKeyIds.Admin
                || (!VaultKeyIds.IsOurs(keyId) && !details.Other.ContainsKey(PasswordUserDetails.MemberName)));
    }

    // Every password has its own salt, so two entries with the same key are copies. Which of them is the original can't
    // be told: a user can copy the own entry to the place of the administrator's, or the administrator's to another kid.
    private static string[] FindCopies(JweFile file, JweRecipientEntry adminEntry, byte[] adminKek)
        => file.Recipients
            .Where(entry => entry.KeyId != adminEntry.KeyId && IsOpenedBy(entry, adminKek))
            .Select(entry => entry.KeyId)
            .ToArray();

    private static bool IsOpenedBy(JweRecipientEntry entry, byte[] kek)
    {
        byte[] encryptedKey = entry.EncryptedKey;
        byte[]? cek = encryptedKey.Length == KeyWrapping.WrappedKeyLength ? KeyWrapping.TryUnwrap(kek, encryptedKey) : null;
        ZeroingOperations.ZeroMemory(cek);
        return cek is not null;
    }
}
