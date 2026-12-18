using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// The file vault.uvf, which holds the seeds of a vault and the list of those who can open it. Open or create it, change
/// it, and write the bytes that <see cref="Save"/> returns. Dispose it to wipe keys of changes that were not saved.
/// </summary>
/// <remarks>
/// <para>
/// Everybody who can open the file can read and change everything in the vault, and can also write a payload of their
/// own, for instance with another recipient. Review <see cref="Users"/> before saving. Only somebody with the admin
/// password can save with this class. But the file can't prove who the administrator is: a user who writes a file in
/// which the own entry takes the place of the administrator's, and no other password user is left, can save that file.
/// </para>
/// <para>
/// After every save, store <see cref="SeedDigests"/> outside the vault and pass them to the next <c>Open</c>. Without
/// them, a removed user with access to the storage can put the old file back.
/// </para>
/// <para>Instances are not thread-safe.</para>
/// </remarks>
public sealed partial class UvfVaultFile : IDisposable
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly VaultFileSettings _settings;
    private readonly JsonObject _protectedHeader;

    // The file as read or last saved. Null until a new vault is saved for the first time.
    private JweFile? _file;
    private string? _adminKeyId;

    // Cost of the admin password, once that password has proven it. Null if the file was opened by somebody else.
    private KeyDerivationParameters? _adminCost;

    // Null after Dispose.
    private UvfPayload? _payload;
    private bool _isDisposed;

    private UvfVaultFile(JsonObject protectedHeader, UvfPayload payload, VaultFileSettings settings)
    {
        _protectedHeader = protectedHeader;
        _settings = settings;
        _payload = payload;
        _details = CopyDetails(payload);
    }

    /// <summary>
    /// The payload as read or last saved; changes show up in it when they are saved. It contains the seeds: never log
    /// it. Don't modify it. It belongs to this object, which wipes it when it is disposed or saved: use
    /// <see cref="UvfPayload.Clone"/> to keep it longer.
    /// </summary>
    public UvfPayload Payload
    {
        get
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            return _payload!;
        }
    }

    /// <summary>The spec version of the file.</summary>
    public int SpecVersion => Payload.SpecVersion;

    /// <summary>The digests to pin: those of all seeds in <see cref="Payload"/>. They are not secret.</summary>
    public IReadOnlyList<byte[]> SeedDigests => SeedPins.DigestsOf(Payload);

    /// <summary>Creates the file of a new vault with its first seed. It has no users yet, and nothing is written.</summary>
    /// <exception cref="ArgumentException">
    /// An option is out of bounds. For the key derivation these are 210,000 to 1,000,000 iterations for PBES2, and for
    /// scrypt N = 32768, 65536 or 131072 with r = 8 and p = 1.
    /// </exception>
    public static UvfVaultFile Create(UvfVaultOptions options, char[] adminPassword)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Kdf);
        options.Kdf.Validate();
        return Create(options, adminPassword, VaultFileSettings.Default);
    }

    /// <summary>
    /// Creates a file for an existing vault whose seeds are known, for instance from its recovery key. It has no users
    /// yet, and nothing is written.
    /// </summary>
    /// <param name="payload">The payload without recipients. It is checked when the file is saved.</param>
    /// <param name="adminPassword">The new admin password.</param>
    public static UvfVaultFile Restore(UvfPayload payload, char[] adminPassword)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(adminPassword);
        UvfPayload own = payload.Clone();
        try
        {
            own.RecipientDetails.Clear();
            return ForNewAdmin(
                UvfProtectedHeader.Create(own.SpecVersion), own, KeyDerivationParameters.Default(), adminPassword, VaultFileSettings.Default);
        }
        catch
        {
            own.Dispose();
            throw;
        }
    }

    /// <summary>Opens, checks and decrypts a file.</summary>
    /// <param name="content">The content of vault.uvf.</param>
    /// <param name="key">The password or private key of the administrator or of any user.</param>
    /// <param name="pins">The stored digests of all seeds this application has seen in the vault.</param>
    /// <param name="expectedRecipient">
    /// The user ID or kid the key probably belongs to, which is tried first. With many users this saves a lot of time.
    /// It may be wrong. Without it, the administrator comes first.
    /// </param>
    /// <exception cref="InvalidCredentialException">The password or key is wrong.</exception>
    /// <exception cref="VaultFileRolledBackException">A pinned seed is missing: the file is an older or forged version.</exception>
    /// <exception cref="InvalidVaultFileException">The file is damaged or does not conform to the specification.</exception>
    /// <exception cref="RecipientSearchLimitException">The right recipient was not found in reasonable time.</exception>
    public static UvfVaultFile Open(byte[] content, IRecipientKey key, SeedPins pins, string? expectedRecipient = null)
        => Open(content, key, pins, expectedRecipient, VaultFileSettings.Default);

    /// <summary>Whether the content has the form of a vault file. An incompletely written file does not.</summary>
    public static bool HasValidForm(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            Parse(content);
            return true;
        }
        catch (InvalidVaultFileException)
        {
            return false;
        }
    }

    internal static UvfVaultFile Create(UvfVaultOptions options, char[] adminPassword, VaultFileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(adminPassword);
        JsonObject protectedHeader = UvfProtectedHeader.Create(options.SpecVersion);
        EnsureThresholdAllowed(options);
        if (!AdminKeyCost.IsInRange(options.Kdf, settings.MinIterations))
        {
            throw new ArgumentException(
                $"The cost of the key derivation is not allowed. PBES2: {settings.MinIterations} to {AdminKeyCost.MaxIterations} " +
                $"iterations. Scrypt: N a power of two from {ScryptParameters.DefaultCost} to {AdminKeyCost.MaxScryptCost}, " +
                $"r = {ScryptParameters.DefaultBlockSize}, p = {ScryptParameters.DefaultParallelization}.",
                nameof(options));
        }

        var payload = new UvfPayload
        {
            SpecVersion = options.SpecVersion,
            FileFormat = UvfSpec.FileFormat,
            NameFormat = UvfSpec.NameFormat,
            Kdf = UvfSpec.KdfName,
            KdfSalt = Base64Url.Encode(RandomNumberGenerator.GetBytes(UvfSpec.KdfSaltLength)),
            NameShorteningThreshold = options.NameShorteningThreshold,
        };
        SeedRotation.AddSeed(payload, settings.DrawSeed);
        payload.InitialSeed = payload.LatestSeed;
        return ForNewAdmin(protectedHeader, payload, options.Kdf, adminPassword, settings);
    }

    // The payload has no recipients yet.
    private static UvfVaultFile ForNewAdmin(
        JsonObject protectedHeader, UvfPayload payload, KeyDerivationParameters kdf, char[] adminPassword, VaultFileSettings settings)
    {
        using var password = new PasswordKey(adminPassword);
        KeyDerivationParameters cost = kdf.Method == KeyDerivationMethod.Scrypt
            ? KeyDerivationParameters.Scrypt(kdf.ScryptN, kdf.ScryptR, kdf.ScryptP)
            : KeyDerivationParameters.Pbkdf2(kdf.Pbkdf2Iterations);
        var admin = new AdminSession { KeyId = VaultKeyIds.Admin, Escrow = null, Cost = cost };
        admin.SetPassword(password);
        var details = new RecipientDetails();
        admin.NextKey!.WriteTo(details);
        payload.RecipientDetails[admin.KeyId] = details;
        return new UvfVaultFile(protectedHeader, payload, settings)
        {
            _adminKeyId = admin.KeyId,
            _adminCost = cost,
            _pendingAdmin = admin,
        };
    }

    internal static UvfVaultFile Open(
        byte[] content,
        IRecipientKey key,
        SeedPins pins,
        string? expectedRecipient,
        VaultFileSettings settings)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(pins);
        JweFile file = Parse(content);
        JweRecipientEntry opened = RecipientSearch.Find(
            RecipientSearch.Order(file.Recipients, expectedRecipient), key, RecipientSearchLimits.Default, out byte[] cek);
        UvfPayload payload = ReadPayload(file, cek, pins);
        try
        {
            string? adminKeyId = AdminSession.FindAdminKeyId(payload, opened.KeyId);
            return new UvfVaultFile(file.ProtectedHeader, payload, settings)
            {
                _file = file,
                _adminKeyId = adminKeyId,
                _adminCost = opened.KeyId == adminKeyId && key is PasswordKey // a key pair proves nothing about a password
                    ? AdminKeyCost.ReadProven(payload.RecipientDetails[adminKeyId], opened, settings.MinIterations)
                    : null,
            };
        }
        catch
        {
            payload.Dispose();
            throw;
        }
    }

    /// <summary>Wipes the keys of changes that were not saved, and the seeds in <see cref="Payload"/>.</summary>
    public void Dispose()
    {
        ForgetChanges();
        _payload?.Dispose();
        _payload = null;
        _isDisposed = true;
    }

    private static JweFile Parse(byte[] content)
    {
        JweFile file;
        try
        {
            file = JweFile.Parse(StrictUtf8.GetString(content));
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidVaultFileException("The vault file is not valid UTF-8.");
        }

        // The validator checks this too, but only after the search, in which copies of one recipient would cost time.
        if (file.Recipients.DistinctBy(entry => entry.KeyId, StringComparer.Ordinal).Count() != file.Recipients.Count)
        {
            throw new InvalidVaultFileException("Two recipients have the same kid.");
        }

        return file;
    }

    // Wipes the content encryption key.
    private static UvfPayload ReadPayload(JweFile file, byte[] cek, SeedPins pins)
    {
        byte[]? utf8Json = null;
        try
        {
            utf8Json = file.Decrypt(cek);
            UvfPayload payload = UvfPayload.Parse(utf8Json, file.SpecVersion);
            try
            {
                UvfPayloadValidator.Validate(file, payload, pins);
                return payload;
            }
            catch
            {
                payload.Dispose();
                throw;
            }
        }
        finally
        {
            ZeroingOperations.ZeroMemory(cek);
            ZeroingOperations.ZeroMemory(utf8Json);
        }
    }

    private static void EnsureThresholdAllowed(UvfVaultOptions options)
    {
        if (!UvfPayloadValidator.IsNameShorteningThresholdAllowed(options.SpecVersion, options.NameShorteningThreshold))
        {
            throw new ArgumentException("The name shortening threshold is not allowed for this spec version.", nameof(options));
        }
    }
}
