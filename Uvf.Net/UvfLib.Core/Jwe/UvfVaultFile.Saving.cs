using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe.Recipients;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <content>Writing the file (implementation-notes.md, "Writing").</content>
public sealed partial class UvfVaultFile
{
    /// <summary>
    /// Encrypts the file with a fresh key for the administrator and all <see cref="Users"/>. If this throws, nothing has
    /// changed: the cause can be fixed and the call repeated. Afterwards this object corresponds to the returned bytes.
    /// </summary>
    /// <param name="adminPassword">
    /// The admin password. After a change it is the new one. It still belongs to the caller.
    /// </param>
    /// <remarks>
    /// Right before replacing the stored file, read it again and compare it with the bytes this object was opened with or
    /// last returned. If they differ, somebody else has saved in the meantime: discard this result, open the new file and
    /// repeat the changes. Otherwise the older list of users would win, and a user who was removed would be back.
    /// </remarks>
    /// <returns>The content of vault.uvf. Replace the old file in one step, so that it can't be lost.</returns>
    /// <exception cref="InvalidCredentialException">The password is not the admin password. A user's password isn't enough.</exception>
    /// <exception cref="RecipientNotRewrappableException">The key can't be wrapped for a recipient, whose kid it names.</exception>
    /// <exception cref="InvalidVaultFileException">The administrator's entry was altered.</exception>
    public byte[] Save(char[] adminPassword)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ArgumentNullException.ThrowIfNull(adminPassword);
        using var password = new PasswordKey(adminPassword);
        AdminSession admin = EnterAdmin(password);
        try
        {
            if (admin.NextKey is null)
            {
                admin.SetPassword(password);
            }

            byte[] content = Write(admin, admin.NextKey!);
            Adopt(content, admin);
            return content;
        }
        finally
        {
            DisposeUnlessPending(admin);
        }
    }

    // Returns the pending session if the admin password was changed, otherwise a new one, which the caller disposes.
    private AdminSession EnterAdmin(PasswordKey password)
    {
        if (_pendingAdmin is not null)
        {
            return _pendingAdmin.NextKey!.IsFrom(password)
                ? _pendingAdmin
                : throw new InvalidCredentialException("This is not the admin password that was set last.");
        }

        AdminSession admin = AdminSession.Unlock(_file!, _payload!, _adminKeyId, password, _settings.MinIterations);
        try
        {
            EnsureUsable(admin);
            return admin;
        }
        catch
        {
            admin.Dispose();
            throw;
        }
    }

    private void EnsureUsable(AdminSession admin)
    {
        if (!_details.ContainsKey(admin.KeyId))
        {
            throw new InvalidOperationException("The administrator can't be removed. Open the file again.");
        }

        // Not once the copy is removed or has a new password: otherwise a user could block the administrator for good by
        // copying the administrator's entry.
        if (admin.CopiedKeyIds.FirstOrDefault(keyId => _details.ContainsKey(keyId) && !_newUserKeys.ContainsKey(keyId)) is { } copy)
        {
            throw new RecipientNotRewrappableException(copy, "It has the same key as the administrator, so one entry is a copy.");
        }
    }

    private byte[] Write(AdminSession admin, AdminKey adminKey)
    {
        byte[] cek = RandomNumberGenerator.GetBytes(JweFile.ContentKeyLength);
        byte[]? utf8Json = null;
        try
        {
            using UvfPayload payload = _payload!.Clone();
            payload.RecipientDetails = _details.ToDictionary(entry => entry.Key, entry => entry.Value.Clone(), StringComparer.Ordinal);
            if (_isSeedPending)
            {
                SeedRotation.AddSeed(payload, _settings.DrawSeed);
            }

            List<JweRecipientEntry> recipients = WrapForAll(payload, admin, adminKey, cek);
            utf8Json = payload.ToUtf8Json();
            return Encoding.UTF8.GetBytes(JweFile.Encrypt(_protectedHeader, utf8Json, cek, recipients).Serialize());
        }
        finally
        {
            ZeroingOperations.ZeroMemory(cek);
            ZeroingOperations.ZeroMemory(utf8Json);
        }
    }

    private List<JweRecipientEntry> WrapForAll(UvfPayload payload, AdminSession admin, AdminKey adminKey, byte[] cek)
    {
        using UserKekEscrow nextEscrow = adminKey.CreateEscrow();
        var writer = new RecipientWriter
        {
            CurrentEscrow = admin.Escrow,
            NextEscrow = nextEscrow,
            NewKeys = _newUserKeys,
            ContentKey = cek,
        };
        adminKey.WriteTo(payload.RecipientDetails[admin.KeyId]);
        var recipients = new List<JweRecipientEntry> { adminKey.Wrap(admin.KeyId, cek) };
        foreach ((string keyId, RecipientDetails details) in payload.RecipientDetails)
        {
            if (keyId != admin.KeyId)
            {
                recipients.Add(writer.Write(keyId, details));
            }
        }

        return recipients;
    }

    // Opens the new file like any application would, so that one that can't be opened is never handed out, and takes over
    // its content. Nothing has been changed before that point, not even who the administrator is: in a file of another
    // application the password decides that, and one that fails must not settle it.
    private void Adopt(byte[] content, AdminSession admin)
    {
        JweFile file = Parse(content);
        byte[] cek = admin.NextKey!.TryUnwrap(file.Recipients.Single(entry => entry.KeyId == admin.KeyId))
            ?? throw new InvalidVaultFileException("The new vault file does not open with the admin password.");
        UvfPayload payload = ReadPayload(file, cek, new SeedPins(SeedDigests));

        _file = file;
        SettleAdmin(admin);
        _payload!.Dispose();
        _payload = payload;
        _details = CopyDetails(payload);
        ForgetChanges();
    }

    private void SettleAdmin(AdminSession admin)
    {
        _adminKeyId = admin.KeyId;
        _adminCost = admin.Cost;
    }

    private void ForgetChanges()
    {
        foreach (PasswordUserKey key in _newUserKeys.Values)
        {
            key.Dispose();
        }

        _newUserKeys.Clear();
        _pendingAdmin?.Dispose();
        _pendingAdmin = null;
        _isSeedPending = false;
    }

    private void DisposeUnlessPending(AdminSession admin)
    {
        if (admin != _pendingAdmin)
        {
            admin.Dispose();
        }
    }
}
