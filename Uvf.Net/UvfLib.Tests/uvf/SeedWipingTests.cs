using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Master;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>No seed that was read from a vault file stays in memory after a call, whether it succeeds or fails.</summary>
[TestClass]
public class SeedWipingTests
{
    [TestMethod]
    public async Task GetVaultUsers_Seeds_Wiped()
    {
        using VaultFolder folder = await CreateVaultAsync();

        await AssertWipedAsync(() => VaultManager.GetVaultUsersAsync(folder.Path, VaultFolder.Admin));
    }

    [TestMethod]
    public async Task StaticEdit_Seeds_Wiped()
    {
        using VaultFolder folder = await CreateVaultAsync();

        await AssertWipedAsync(() => VaultManager.RotateVaultKeysAsync(folder.Path, VaultFolder.Admin));
    }

    [TestMethod]
    public async Task StaticEditThatFails_Seeds_Wiped()
    {
        using VaultFolder folder = await CreateVaultAsync();

        await AssertWipedAsync(() => Assert.ThrowsExceptionAsync<KeyNotFoundException>(
            () => VaultManager.RemoveUserFromVaultAsync(folder.Path, VaultFolder.Admin, "nobody")));
    }

    [TestMethod]
    public async Task LoadAndClose_Seeds_Wiped()
    {
        using VaultFolder folder = await CreateVaultAsync();

        await AssertWipedAsync(async () => (await folder.LoadAsync()).Dispose());
    }

    [TestMethod]
    public async Task CreateRecoveryKey_Seeds_Wiped()
    {
        using VaultFolder folder = await CreateVaultAsync();

        await AssertWipedAsync(() => VaultManager.CreateUvfRecoveryKeyAsync(folder.Storage, "/", VaultFolder.Admin));
    }

    [TestMethod]
    public async Task Open_RolledBackFile_SeedsWiped()
    {
        byte[] content = WithUsers();
        SeedPins pins;
        using (UvfVaultFile newer = Open(Edit(content, vault => vault.RotateSeed())))
        {
            pins = new SeedPins(newer.SeedDigests);
        }

        await AssertWipedAsync(() => Task.FromResult(
            Assert.ThrowsException<VaultFileRolledBackException>(() => Open(content, pins: pins))));
    }

    [TestMethod]
    public async Task Parse_WrongMemberAfterTheSeeds_SeedsWiped()
    {
        byte[] json = System.Text.Encoding.UTF8.GetBytes("""{"seeds":{"AAAAAA":"AQ","AAAAAQ":"Ag"},"latestSeed":1}""");

        await AssertWipedAsync(() => Task.FromResult(
            Assert.ThrowsException<InvalidVaultFileException>(() => UvfPayload.Parse(json, 2))));
    }

    [TestMethod]
    public async Task Restore_InvalidPassword_SeedsWiped()
    {
        using UvfVaultFile file = Open(WithUsers());
        using UvfPayload payload = file.Payload.Clone();

        await AssertWipedAsync(() =>
        {
            Assert.ThrowsException<InvalidPassphraseException>(() => UvfVaultFile.Restore(payload, new[] { '\ud800' }));
            return Task.CompletedTask;
        });
    }

    private static async Task<VaultFolder> CreateVaultAsync()
    {
        VaultFolder folder = await VaultFolder.CreateAsync();
        (await folder.CreateVaultAsync()).Dispose();
        return folder;
    }

    private static async Task AssertWipedAsync(Func<Task> action)
    {
        using SeedReads reads = SeedReads.Begin();

        await action();

        Assert.AreNotEqual(0, reads.Seeds.Count, "Nothing was read.");
        Assert.AreEqual(0, reads.Seeds.Count(seed => seed.Any(value => value != 0)), $"of {reads.Seeds.Count} seeds were not wiped.");
    }
}
