using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>Users and passwords of an open vault.</summary>
[TestClass]
public class VaultManagerUsersTests
{
    private const string AdminPassword = VaultFiles.AdminPassword;

    [TestMethod]
    public async Task Users_PublicKeyUserAdded_HasFingerprint()
    {
        using var directory = new TempDirectory();
        using VaultManager vault = await CreateAsync(directory);
        byte[] spki = VaultFiles.CarolKey.ExportSubjectPublicKeyInfo();

        await vault.AddPublicKeyUserAsync(AdminPassword.ToCharArray(), "carol", spki);

        VaultRecipient carol = vault.Users.Single();
        Assert.AreEqual("carol", carol.UserId);
        Assert.AreEqual(Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant(), carol.Fingerprint);
        using VaultManager opened = await VaultManager.LoadUvfVaultWithKeyAsync(directory.Path, VaultFiles.CarolKey, "carol");
        Assert.AreEqual(carol, opened.Users.Single());
    }

    [TestMethod]
    public async Task RemoveUser_VaultIsOpen_NewFilesUseTheNewSeed()
    {
        using var directory = new TempDirectory();
        using VaultManager vault = await CreateAsync(directory);
        await vault.AddUserAsync(AdminPassword.ToCharArray(), "bob", "bob's password".ToCharArray());
        await vault.WriteAllTextAsync("/before.txt", "before");
        string[] known = DigestsOf(vault);

        await vault.RemoveUserAsync(AdminPassword.ToCharArray(), "bob");

        string added = DigestsOf(vault).Except(known).Single();
        string[] files = directory.Files();
        await vault.WriteAllTextAsync("/after.txt", "after");
        byte[] header = File.ReadAllBytes(directory.Files().Except(files).Single());
        Assert.AreEqual(
            SeedId.FromDigest(Convert.FromHexString(added)), BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(UvfSpec.SeedIdLength)));

        using VaultManager reopened = await VaultManager.LoadUvfVaultAsync(directory.Path, AdminPassword.ToCharArray());
        foreach (VaultManager reader in new[] { vault, reopened })
        {
            Assert.AreEqual("before", await reader.ReadAllTextAsync("/before.txt"));
            Assert.AreEqual("after", await reader.ReadAllTextAsync("/after.txt"));
            Assert.AreEqual(0, reader.Users.Count);
        }

        await Assert.ThrowsExceptionAsync<InvalidCredentialException>(
            () => VaultManager.LoadUvfVaultAsync(directory.Path, "bob's password".ToCharArray(), "bob"));
    }

    [TestMethod]
    public async Task PasswordChanges_VaultIsOpen_SeedDigestsAreThoseOfTheFile()
    {
        using var directory = new TempDirectory();
        using VaultManager vault = await CreateAsync(directory);
        await vault.AddUserAsync(AdminPassword.ToCharArray(), "bob", "old".ToCharArray());
        await vault.AddPublicKeyUserAsync(AdminPassword.ToCharArray(), "carol", VaultFiles.CarolKey.ExportSubjectPublicKeyInfo());

        await vault.ChangeUserPasswordAsync(AdminPassword.ToCharArray(), "bob", "new".ToCharArray());
        await AssertStateAsync(directory, vault, "new", "bob", seeds: 2, users: 2);

        await vault.ChangeAdminPasswordAsync(AdminPassword.ToCharArray(), "second".ToCharArray());
        await AssertStateAsync(directory, vault, "second", null, seeds: 3, users: 2);
        await AssertStateAsync(directory, vault, "new", "bob", seeds: 3, users: 2);

        await vault.ReplaceCompromisedAdminPasswordAsync("second".ToCharArray(), "third".ToCharArray());
        await AssertStateAsync(directory, vault, "third", null, seeds: 4, users: 1);

        await vault.RemoveRecipientAsync("third".ToCharArray(), VaultFiles.CarolKeyId);
        await AssertStateAsync(directory, vault, "third", null, seeds: 5, users: 0);
    }

    [TestMethod]
    public async Task AddUser_WrongAdminPassword_ThrowsAndChangesNothing()
    {
        using var directory = new TempDirectory();
        using VaultManager vault = await CreateAsync(directory);
        byte[] before = File.ReadAllBytes(directory.VaultFile);

        await Assert.ThrowsExceptionAsync<InvalidCredentialException>(
            () => vault.AddUserAsync("wrong".ToCharArray(), "bob", "bob's password".ToCharArray()));

        CollectionAssert.AreEqual(before, File.ReadAllBytes(directory.VaultFile));
        Assert.AreEqual(0, vault.Users.Count);
    }

    [TestMethod]
    public async Task StaticUserChange_Always_ReturnsDigestsToPin()
    {
        using var directory = new TempDirectory();
        IReadOnlyList<byte[]> digests;
        using (VaultManager vault = await CreateAsync(directory))
        {
            digests = vault.SeedDigests;
        }

        byte[] older = File.ReadAllBytes(directory.VaultFile);
        IReadOnlyList<byte[]> rotated = await VaultManager.RotateVaultKeysAsync(directory.Path, AdminPassword.ToCharArray(), new SeedPins(digests));

        Assert.AreEqual(2, rotated.Count);
        File.WriteAllBytes(directory.VaultFile, older);
        await Assert.ThrowsExceptionAsync<VaultFileRolledBackException>(() => VaultManager.AddUserToVaultAsync(
            directory.Path, AdminPassword.ToCharArray(), "bob", "bob's password".ToCharArray(), new SeedPins(rotated)));
    }

    /// <summary>Without the name, the costly recipients before bob use up what a search may cost.</summary>
    [TestMethod]
    public async Task LoadUvfVault_UserNamed_TriesThatUserFirst()
    {
        using var directory = new TempDirectory();
        VaultFileSample sample = VaultFileSample.Load(VaultFiles.WithUsers(), VaultFiles.AdminKeyId, AdminPassword);
        for (int i = 0; i < 6; i++)
        {
            string keyId = $"{VaultFiles.BobKeyId}{i}";
            int iterations = i < 5 ? 5_000_000 : 4_999_000; // with the administrator 30 million
            JsonNode costly = VaultFileSample.Recipient(
                "PBES2-HS512+A256KW", keyId, $"\"p2s\":\"AAAAAAAAAAAAAAAAAAAAAA\",\"p2c\":{iterations}");
            costly["encrypted_key"] = new string('A', 54);
            sample.Recipients.Insert(0, costly);
            sample.Payload["recipientDetails"]![keyId] = new JsonObject { ["alg"] = "PBES2-HS512+A256KW" };
        }

        File.WriteAllBytes(directory.VaultFile, sample.ToBytes());

        using VaultManager vault = await VaultManager.LoadUvfVaultAsync(directory.Path, VaultFiles.BobPassword.ToCharArray(), "bob");

        Assert.AreEqual(1, vault.SeedDigests.Count);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task CreateUvfVault_SpecVersion_IsInEveryHeader(int version)
    {
        using var directory = new TempDirectory();
        var options = new UvfVaultOptions(version, null, KeyDerivationParameters.Default());
        using (VaultManager vault = await VaultManager.CreateUvfVaultAsync(directory.Path, AdminPassword.ToCharArray(), options))
        {
            await vault.CreateDirectoryAsync("/folder");
            await vault.WriteAllTextAsync("/folder/file.txt", "content");
        }

        string[] files = directory.Files().Except(new[] { directory.VaultFile }).ToArray();
        Assert.IsTrue(files.Length >= 3, "Two copies of dir.uvf and the file were expected.");
        Assert.IsTrue(files.All(file => File.ReadAllBytes(file)[3] == version));
        using VaultManager reopened = await VaultManager.LoadUvfVaultAsync(directory.Path, AdminPassword.ToCharArray());
        Assert.AreEqual("content", await reopened.ReadAllTextAsync("/folder/file.txt"));
    }

    private static Task<VaultManager> CreateAsync(TempDirectory directory)
        => VaultManager.CreateUvfVaultAsync(directory.Path, AdminPassword.ToCharArray());

    private static string[] DigestsOf(VaultManager vault) => vault.SeedDigests.Select(Convert.ToHexString).Order().ToArray();

    private static async Task AssertStateAsync(
        TempDirectory directory, VaultManager vault, string password, string? userId, int seeds, int users)
    {
        Assert.AreEqual(seeds, vault.SeedDigests.Count);
        Assert.AreEqual(users, vault.Users.Count);
        using VaultManager reopened = await VaultManager.LoadUvfVaultAsync(directory.Path, password.ToCharArray(), userId);
        CollectionAssert.AreEqual(DigestsOf(vault), DigestsOf(reopened));
        CollectionAssert.AreEquivalent(vault.Users.ToArray(), reopened.Users.ToArray());
    }
}
