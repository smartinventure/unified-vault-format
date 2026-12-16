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
                admin.SetPassword(password, AdminCost(admin.KeyId));
            }

            byte[] content = Write(admin, admin.NextKey!);
            Adopt(content, admin.KeyId, admin.NextKey!);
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
        if (_pendingAdmin is null)
        {
            return AdminSession.Unlock(_file!, Payload, _adminKeyId, password);
        }

        return _pendingAdmin.NextKey!.IsFrom(password)
            ? _pendingAdmin
            : throw new InvalidCredentialException("This is not the admin password that was set last.");
    }

    private KeyDerivationParameters AdminCost(string adminKeyId)
        => _details.TryGetValue(adminKeyId, out RecipientDetails? details)
            ? AdminKeyCost.Read(details, _settings.MinIterations)
            : throw new InvalidOperationException("The administrator can't be removed. Open the file again.");

    private byte[] Write(AdminSession admin, AdminKey adminKey)
    {
        byte[] cek = RandomNumberGenerator.GetBytes(JweFile.ContentKeyLength);
        byte[]? utf8Json = null;
        try
        {
            UvfPayload payload = Payload.Clone();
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
    // its content. Nothing has been changed before that point.
    private void Adopt(byte[] content, string adminKeyId, AdminKey adminKey)
    {
        JweFile file = Parse(content);
        byte[] cek = adminKey.TryUnwrap(file.Recipients.Single(entry => entry.KeyId == adminKeyId))
            ?? throw new InvalidVaultFileException("The new vault file does not open with the admin password.");
        UvfPayload payload = ReadPayload(file, cek, new SeedPins(SeedDigests));

        _file = file;
        _adminKeyId = adminKeyId;
        Payload = payload;
        _details = CopyDetails(payload);
        ForgetChanges();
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
