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
    /// <summary>Creates the session.</summary>
    /// <param name="keyId">The kid of the administrator.</param>
    /// <param name="escrow">The escrow of the file that was read, which then belongs to this object. Null for a new vault.</param>
    public AdminSession(string keyId, UserKekEscrow? escrow)
    {
        KeyId = keyId;
        Escrow = escrow;
    }

    public string KeyId { get; }

    public UserKekEscrow? Escrow { get; }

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
    /// which recipient is the administrator.
    /// </summary>
    /// <exception cref="InvalidCredentialException">It is not the admin password.</exception>
    /// <exception cref="InvalidVaultFileException">The administrator's entry is malformed or does not belong to this file.</exception>
    public static AdminSession Unlock(JweFile file, UvfPayload payload, string? adminKeyId, PasswordKey password)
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
            EnsureKeyOfNobodyElse(file, entry, kek!);
            return new AdminSession(entry.KeyId, new UserKekEscrow(kek));
        }
        finally
        {
            ZeroingOperations.ZeroMemory(cek);
            ZeroingOperations.ZeroMemory(kek);
        }
    }

    /// <summary>Sets the admin password for the next file and derives its key.</summary>
    public void SetPassword(PasswordKey password, KeyDerivationParameters cost)
    {
        var key = new AdminKey(password, cost);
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
        if (candidates.Length == 1)
        {
            return candidates[0];
        }

        JweRecipientEntry found = RecipientSearch.Find(candidates, password, RecipientSearchLimits.Default, out byte[] cek);
        ZeroingOperations.ZeroMemory(cek);
        return found;
    }

    // Entries of our users are never the administrator's, also if somebody removed or renamed the real one.
    private static bool CanBeAdmin(string keyId, UvfPayload payload)
    {
        RecipientDetails details = payload.RecipientDetails[keyId];
        return KeyAlgorithm.KindOf(details.Alg) == KeyAlgorithmKind.Symmetric
            && !details.Other.ContainsKey(PasswordUserDetails.MemberName)
            && (keyId == VaultKeyIds.Admin || !VaultKeyIds.IsOurs(keyId));
    }

    // Every password has its own salt, so two entries with the same key are copies: a user's entry posing as the admin's.
    private static void EnsureKeyOfNobodyElse(JweFile file, JweRecipientEntry adminEntry, byte[] adminKek)
    {
        foreach (JweRecipientEntry entry in file.Recipients)
        {
            byte[] encryptedKey = entry.EncryptedKey;
            if (entry.KeyId == adminEntry.KeyId || encryptedKey.Length != KeyWrapping.WrappedKeyLength)
            {
                continue;
            }

            if (KeyWrapping.TryUnwrap(adminKek, encryptedKey) is { } cek)
            {
                ZeroingOperations.ZeroMemory(cek);
                throw new InvalidVaultFileException("The administrator's entry has the key of another recipient.");
            }
        }
    }
}
