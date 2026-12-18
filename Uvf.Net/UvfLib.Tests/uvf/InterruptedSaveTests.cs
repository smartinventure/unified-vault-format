using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>After a crash in the middle of a move vault.uvf is missing, and only temporary files are left.</summary>
[TestClass]
public class InterruptedSaveTests
{
    private const string NewPassword = "new password";

    [TestMethod]
    public async Task Load_OneTemporaryFile_FinishesTheSave()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        vault.Folder.AddTemporaryFile(vault.WithBob);

        using VaultManager bob = await vault.Folder.LoadAsync(VaultFolder.Bob);

        CollectionAssert.AreEqual(vault.WithBob, File.ReadAllBytes(vault.Folder.VaultFile));
        Assert.AreEqual(0, vault.Folder.TemporaryFiles.Length);
        Assert.AreEqual("content", await bob.ReadAllTextAsync("/file.txt"));
    }

    [TestMethod]
    public async Task StaticEditAndRecoveryKey_OneTemporaryFile_FinishTheSave()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string temporaryFile = vault.Folder.AddTemporaryFile(vault.WithBob);
        Assert.AreNotEqual("", await VaultManager.CreateRecoveryKeyAsync(vault.Folder.Storage, "/", VaultFolder.Admin));
        File.Move(vault.Folder.VaultFile, temporaryFile);

        await VaultManager.RemoveUserFromVaultAsync(vault.Folder.Path, VaultFolder.Admin, "bob");

        using VaultManager opened = await vault.Folder.LoadAsync();
        Assert.AreEqual(0, opened.Users.Count);
        Assert.AreEqual(0, vault.Folder.TemporaryFiles.Length);
    }

    [TestMethod]
    public async Task Load_RemovedUserWithStaleAndNewerFile_ChangesNothing()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string stale = vault.Folder.AddTemporaryFile(vault.WithBob);
        string newer = vault.Folder.AddTemporaryFile(vault.BobRemoved);

        // Only the stale one opens with bob's password, both with that of the administrator.
        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(VaultFolder.Bob), stale, newer);
        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(), stale, newer);
    }

    [TestMethod]
    public async Task Load_OldAdminPasswordWithStaleAndNewerFile_ChangesNothing()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string stale = vault.Folder.AddTemporaryFile(vault.WithBob);
        string newer = vault.Folder.AddTemporaryFile(vault.PasswordChanged);

        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(), stale, newer);
        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(NewPassword.ToCharArray()), stale, newer);
    }

    [TestMethod]
    public async Task Load_OtherFileLacksAPinnedSeed_TakesTheLatest()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string stale = vault.Folder.AddTemporaryFile(vault.WithBob);
        vault.Folder.AddTemporaryFile(vault.BobRemoved);

        using VaultManager opened = await vault.Folder.LoadAsync(pins: vault.PinsOfBobRemoved);

        CollectionAssert.AreEqual(vault.BobRemoved, File.ReadAllBytes(vault.Folder.VaultFile));
        CollectionAssert.AreEqual(new[] { stale }, vault.Folder.TemporaryFiles);
    }

    [TestMethod]
    public async Task Load_OnlyFileLacksAPinnedSeed_ChangesNothing()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string stale = vault.Folder.AddTemporaryFile(vault.WithBob);

        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(pins: vault.PinsOfBobRemoved), stale);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Load_IncompleteFileNextToACompleteOne_ChangesNothing(bool hasPins)
    {
        // The incomplete one is the latest save, which removed bob. Pins from before that don't tell.
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string older = vault.Folder.AddTemporaryFile(vault.WithBob);
        string latest = vault.Folder.AddTemporaryFile(vault.BobRemoved[..(vault.BobRemoved.Length / 2)]);
        SeedPins? pins = hasPins ? vault.PinsOfWithBob : null;

        await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(VaultFolder.Bob, pins), older, latest);
        VaultFileMissingException error =
            await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(pins: pins), older, latest);

        CollectionAssert.AreEqual(new[] { Path.GetFileName(latest) }, error.IncompleteFileNames.ToArray());
        StringAssert.Contains(error.Message, $"Incomplete: {Path.GetFileName(latest)}.");
        StringAssert.Contains(error.Message, "can bring back a removed user");
        Assert.IsFalse(error.Message.Contains("deleted", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Load_OnlyDamagedFiles_NamesThem()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string damaged = vault.Folder.AddTemporaryFile(vault.WithBob[..^1]);
        string empty = vault.Folder.AddTemporaryFile(Array.Empty<byte>());

        VaultFileMissingException error = await vault.AssertUndecidedAsync(() => vault.Folder.LoadAsync(), damaged, empty);

        Assert.AreEqual(2, error.IncompleteFileNames.Count);
        StringAssert.Contains(error.Message, "None of them can be used");
        Assert.IsFalse(error.Message.Contains("rename", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Load_WrongPassword_IsReportedAsSuch(bool hasDamagedFile)
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string good = vault.Folder.AddTemporaryFile(vault.WithBob);
        if (hasDamagedFile)
        {
            vault.Folder.AddTemporaryFile(vault.WithBob[..10]);
        }

        await Assert.ThrowsExceptionAsync<InvalidCredentialException>(() => vault.Folder.LoadAsync("wrong".ToCharArray()));

        Assert.IsFalse(File.Exists(vault.Folder.VaultFile));
        CollectionAssert.AreEqual(vault.WithBob, File.ReadAllBytes(good));
    }

    [TestMethod]
    public async Task LoadAndSave_VaultFileExists_LeaveTemporaryFilesAlone()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        File.WriteAllBytes(vault.Folder.VaultFile, vault.WithBob);
        string other = vault.Folder.AddTemporaryFile(vault.BobRemoved);

        using VaultManager opened = await vault.Folder.LoadAsync();
        await opened.RotateSeedAsync(VaultFolder.Admin);

        Assert.AreEqual(1, opened.Users.Count);
        CollectionAssert.AreEqual(new[] { other }, vault.Folder.TemporaryFiles);
        CollectionAssert.AreEqual(vault.BobRemoved, File.ReadAllBytes(other));
    }

    [TestMethod]
    public async Task RecoverUvfVault_TemporaryFiles_WritesAnewAndSetsThemAside()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        string stale = vault.Folder.AddTemporaryFile(vault.WithBob);

        await VaultManager.RecoverUvfVaultAsync(vault.Folder.Storage, "/", vault.RecoveryKey, NewPassword.ToCharArray());

        using VaultManager opened = await vault.Folder.LoadAsync(NewPassword.ToCharArray());
        Assert.AreEqual("content", await opened.ReadAllTextAsync("/file.txt"));
        Assert.AreEqual(0, vault.Folder.TemporaryFiles.Length);
        CollectionAssert.AreEqual(vault.WithBob, File.ReadAllBytes(stale + ".bak"));
    }

    [TestMethod]
    public async Task CreateRecoveryKey_OlderFilePutBack_IsNoticedWithPins()
    {
        using CrashedVault vault = await CrashedVault.CreateAsync();
        File.WriteAllBytes(vault.Folder.VaultFile, vault.BobRemoved);
        using VaultManager opened = await vault.Folder.LoadAsync();
        File.WriteAllBytes(vault.Folder.VaultFile, vault.WithBob);

        await Assert.ThrowsExceptionAsync<VaultFileRolledBackException>(() => opened.CreateRecoveryKeyAsync(VaultFolder.Admin));
        await Assert.ThrowsExceptionAsync<VaultFileRolledBackException>(() => VaultManager.CreateRecoveryKeyAsync(
            vault.Folder.Storage, "/", VaultFolder.Admin, pins: vault.PinsOfBobRemoved));
    }

    /// <summary>A folder without vault.uvf, and versions of that file.</summary>
    private sealed record CrashedVault(
        VaultFolder Folder, byte[] WithBob, byte[] BobRemoved, byte[] PasswordChanged, SeedPins PinsOfWithBob, SeedPins PinsOfBobRemoved, string RecoveryKey) : IDisposable
    {
        public static async Task<CrashedVault> CreateAsync()
        {
            VaultFolder folder = await VaultFolder.CreateAsync();
            using VaultManager vault = await folder.CreateVaultAsync();
            await vault.AddUserAsync(VaultFolder.Admin, "bob", VaultFolder.Bob);
            await vault.WriteAllTextAsync("/file.txt", "content");
            string recoveryKey = await vault.CreateRecoveryKeyAsync(VaultFolder.Admin);
            byte[] withBob = File.ReadAllBytes(folder.VaultFile);
            var pinsOfWithBob = new SeedPins(vault.SeedDigests);
            await VaultManager.ChangeUvfAdminPasswordAsync(folder.Path, VaultFolder.Admin, NewPassword.ToCharArray());
            byte[] passwordChanged = File.ReadAllBytes(folder.VaultFile);
            File.WriteAllBytes(folder.VaultFile, withBob);
            await vault.RemoveUserAsync(VaultFolder.Admin, "bob");
            byte[] bobRemoved = File.ReadAllBytes(folder.VaultFile);
            File.Delete(folder.VaultFile);
            return new CrashedVault(folder, withBob, bobRemoved, passwordChanged, pinsOfWithBob, new SeedPins(vault.SeedDigests), recoveryKey);
        }

        public async Task<VaultFileMissingException> AssertUndecidedAsync(Func<Task> open, params string[] files)
        {
            string[] before = files.Select(HashOf).ToArray();

            var error = await Assert.ThrowsExceptionAsync<VaultFileMissingException>(open);

            CollectionAssert.AreEquivalent(files.Select(Path.GetFileName).ToArray(), error.FileNames.ToArray());
            Assert.IsFalse(error.Message.Contains("bob", StringComparison.Ordinal));
            Assert.IsFalse(File.Exists(Folder.VaultFile));
            CollectionAssert.AreEqual(before, files.Select(HashOf).ToArray());
            return error;
        }

        public void Dispose() => Folder.Dispose();

        private static string HashOf(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    }
}
