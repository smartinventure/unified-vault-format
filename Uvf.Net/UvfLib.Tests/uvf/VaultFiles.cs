using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Vault;

namespace UvfLib.Tests.Uvf;

/// <summary>Creates and opens vault files with few iterations.</summary>
internal static class VaultFiles
{
    public const string AdminKeyId = "io.speedbits.uvf.admin";
    public const string BobKeyId = "io.speedbits.uvf.user.bob";
    public const string AnnaKeyId = "io.speedbits.uvf.user.anna";
    public const string CarolKeyId = "io.speedbits.uvf.pubkey.carol";
    public const string AdminPassword = "admin password";
    public const string BobPassword = "bob's password";
    public const string AnnaPassword = "anna's password";

    /// <summary>The key pair of carol. P-384 keys are slow to create, so all tests share it.</summary>
    public static readonly ECDiffieHellman CarolKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP384);

    public static readonly VaultFileSettings Settings =
        VaultFileSettings.Default with { MinIterations = Pbes2Parameters.MinIterations };

    /// <summary>The seeds of a payload as base64url by their ID, to compare them by value.</summary>
    public static SortedDictionary<string, string> SeedTexts(UvfPayload payload)
        => new(payload.Seeds.ToDictionary(entry => entry.Key, entry => UvfLib.Core.Common.Base64Url.Encode(entry.Value)), StringComparer.Ordinal);

    public static UvfVaultOptions Options => UvfVaultOptions.Default with
    {
        Kdf = KeyDerivationParameters.Pbkdf2(Pbes2Parameters.MinIterations),
    };

    public static UvfVaultFile Create(VaultFileSettings? settings = null)
        => UvfVaultFile.Create(Options, AdminPassword.ToCharArray(), settings ?? Settings);

    /// <summary>The keys of a new vault, without a file.</summary>
    public static VaultHandler NewHandler()
    {
        using UvfVaultFile file = Create();
        return VaultHandler.LoadUvfVault(file.Payload, file.SpecVersion);
    }

    /// <summary>A saved file with the administrator, the password users bob and anna, and carol with her key pair.</summary>
    public static byte[] WithUsers()
    {
        using UvfVaultFile vault = Create();
        vault.AddPasswordUser("bob", BobPassword.ToCharArray());
        vault.AddPasswordUser("anna", AnnaPassword.ToCharArray());
        vault.AddPublicKeyUser("carol", CarolKey.ExportSubjectPublicKeyInfo());
        return vault.Save(AdminPassword.ToCharArray());
    }

    public static UvfVaultFile Open(
        byte[] content, string password = AdminPassword, SeedPins? pins = null, string? expectedRecipient = null)
    {
        using var key = new PasswordKey(password.ToCharArray());
        return UvfVaultFile.Open(content, key, pins ?? SeedPins.None, expectedRecipient, Settings);
    }

    public static UvfVaultFile OpenAsCarol(byte[] content)
        => UvfVaultFile.Open(content, new EcdhPrivateKey(CarolKey), SeedPins.None, null, Settings);

    public static byte[] Save(this UvfVaultFile vault, string password = AdminPassword) => vault.Save(password.ToCharArray());

    /// <summary>Opens a file, changes it and saves it.</summary>
    public static byte[] Edit(byte[] content, Action<UvfVaultFile> change, string newAdminPassword = AdminPassword)
    {
        using UvfVaultFile vault = Open(content);
        change(vault);
        return vault.Save(newAdminPassword);
    }

    public static JweFile Parse(byte[] content) => JweFile.Parse(Encoding.UTF8.GetString(content));

    public static JweRecipientEntry EntryOf(byte[] content, string keyId)
        => Parse(content).Recipients.Single(entry => entry.KeyId == keyId);

    public static string[] KeyIdsOf(byte[] content) => Parse(content).Recipients.Select(entry => entry.KeyId).ToArray();

    public static void AssertOpens(byte[] content, string password)
    {
        using UvfVaultFile vault = Open(content, password);
        Assert.AreNotEqual(0, vault.Payload.Seeds.Count);
    }

    public static void AssertDoesNotOpen(byte[] content, string password)
        => Assert.ThrowsException<InvalidCredentialException>(() => Open(content, password));

    /// <summary>Checks that saving fails because of this recipient, and that the message names it.</summary>
    public static void AssertNotRewrappable(UvfVaultFile vault, string keyId)
    {
        RecipientNotRewrappableException e = Assert.ThrowsException<RecipientNotRewrappableException>(() => vault.Save());
        Assert.AreEqual(keyId, e.KeyId);
        StringAssert.Contains(e.Message, keyId);
    }
}
