using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Master;
using UvfLib.Master.Common;
using UvfLib.Tests.integration;

namespace UvfLib.Tests.Uvf;

/// <summary>vault.uvf holds the only copy of the seeds: it must not get lost, overwritten or replaced by an older one.</summary>
[TestClass]
public class VaultFileSafetyTests
{
    private const string FileName = "vault.uvf";
    private const string AdminPassword = "admin password";
    private static readonly byte[] s_old = Encoding.UTF8.GetBytes("old content, longer than the new one");
    private static readonly byte[] s_new = Encoding.UTF8.GetBytes("new content");

    [TestMethod]
    [DataRow(nameof(IStorage.OpenAsync))]
    [DataRow(nameof(IStorage.WriteAsync))]
    [DataRow(nameof(IStorage.FlushToDiskAsync))]
    [DataRow(nameof(IStorage.MoveAsync))]
    public async Task ReplaceAsync_FailureWhileWriting_KeepsOldFile(string failingCall)
    {
        using var directory = new TempDirectory();
        File.WriteAllBytes(directory.VaultFile, s_old);
        (IStorage storage, RecordingStorageProxy recorder) = await OpenStorageAsync(directory);
        recorder.BeforeCall = FailOn(failingCall);

        await Assert.ThrowsExceptionAsync<IOException>(
            () => new VaultFileStore(storage, "/").ReplaceAsync(FileName, s_new, CancellationToken.None));

        CollectionAssert.AreEqual(s_old, File.ReadAllBytes(directory.VaultFile));
        Assert.AreEqual(1, directory.Files().Length, "The temporary file is still there.");
    }

    [TestMethod]
    public async Task ReplaceAsync_FileOfAnotherSaver_IsLeftAlone()
    {
        using var directory = new TempDirectory();
        File.WriteAllBytes(directory.VaultFile, s_old);
        File.WriteAllBytes($"{directory.VaultFile}.{Guid.NewGuid():N}.tmp", new byte[10_000]);
        (IStorage storage, RecordingStorageProxy recorder) = await OpenStorageAsync(directory);

        await new VaultFileStore(storage, "/").ReplaceAsync(FileName, s_new, CancellationToken.None);

        CollectionAssert.AreEqual(s_new, File.ReadAllBytes(directory.VaultFile));
        Assert.AreEqual(2, directory.Files().Length);
        List<string> calls = recorder.Calls;
        Assert.IsTrue(
            calls.IndexOf(nameof(IStorage.FlushToDiskAsync)) is >= 0 and var flush && flush < calls.IndexOf(nameof(IStorage.MoveAsync)),
            "The content has to be on the disk before it takes the place of the old file.");
    }

    [TestMethod]
    public async Task LoadAsync_WithOlderPinnedFile_Throws()
    {
        using var directory = new TempDirectory();
        using VaultManager vault = await VaultManager.CreateUvfVaultAsync(directory.Path, AdminPassword.ToCharArray());
        byte[] older = File.ReadAllBytes(directory.VaultFile);
        await vault.RotateSeedAsync(AdminPassword.ToCharArray());
        var pins = new SeedPins(vault.SeedDigests);
        using (await VaultManager.LoadUvfVaultAsync(directory.Path, AdminPassword.ToCharArray(), pins: pins))
        {
        }

        File.WriteAllBytes(directory.VaultFile, older);

        await Assert.ThrowsExceptionAsync<VaultFileRolledBackException>(
            () => VaultManager.LoadUvfVaultAsync(directory.Path, AdminPassword.ToCharArray(), pins: pins));
    }

    [TestMethod]
    public async Task CreateUvfVault_VaultFileExists_Throws()
    {
        using var directory = new TempDirectory();
        File.WriteAllBytes(directory.VaultFile, s_old);

        await Assert.ThrowsExceptionAsync<IOException>(
            () => VaultManager.CreateUvfVaultAsync(directory.Path, AdminPassword.ToCharArray()));

        CollectionAssert.AreEqual(s_old, File.ReadAllBytes(directory.VaultFile));
        Assert.AreEqual(1, directory.Files().Length);
    }

    [TestMethod]
    public async Task CreateUvfVault_ExistenceCheckFails_ThrowsAndWritesNothing()
    {
        using var directory = new TempDirectory();
        File.WriteAllBytes(directory.VaultFile, s_old);
        (IStorage storage, RecordingStorageProxy recorder) = await OpenStorageAsync(directory);
        recorder.BeforeCall = FailOn(nameof(IStorage.TryGetFileInfoAsync));

        await Assert.ThrowsExceptionAsync<IOException>(
            () => VaultManager.CreateUvfVaultAsync(storage, AdminPassword.ToCharArray(), "/"));

        CollectionAssert.AreEqual(s_old, File.ReadAllBytes(directory.VaultFile));
        CollectionAssert.DoesNotContain(recorder.Calls, nameof(IStorage.OpenAsync));
    }

    [TestMethod]
    public async Task CreateUvfVault_AnotherOneIsCreatedMeanwhile_Throws()
    {
        using var directory = new TempDirectory();
        (IStorage storage, RecordingStorageProxy recorder) = await OpenStorageAsync(directory);
        recorder.BeforeCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync))
            {
                File.WriteAllBytes(directory.VaultFile, s_old);
            }
        };

        await Assert.ThrowsExceptionAsync<IOException>(
            () => VaultManager.CreateUvfVaultAsync(storage, AdminPassword.ToCharArray(), "/"));

        CollectionAssert.AreEqual(s_old, File.ReadAllBytes(directory.VaultFile));
    }

    [TestMethod]
    public async Task Save_FileChangedSinceItWasOpened_Throws()
    {
        using var directory = new TempDirectory();
        using VaultManager stale = await VaultManager.CreateUvfVaultAsync(directory.Path, AdminPassword.ToCharArray());
        await stale.AddUserAsync(AdminPassword.ToCharArray(), "bob", "bob's password".ToCharArray());
        await VaultManager.RemoveUserFromVaultAsync(directory.Path, AdminPassword.ToCharArray(), "bob");
        byte[] withoutBob = File.ReadAllBytes(directory.VaultFile);

        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(
            () => stale.AddUserAsync(AdminPassword.ToCharArray(), "anna", "anna's password".ToCharArray()));

        CollectionAssert.AreEqual(withoutBob, File.ReadAllBytes(directory.VaultFile));
    }

    [TestMethod]
    public async Task Save_FileChangedWhileNewOneIsWritten_Throws()
    {
        await using SavingVault vault = await SavingVault.CreateAsync();
        vault.Recorder.BeforeCall = member =>
        {
            if (member == nameof(IStorage.FlushToDiskAsync))
            {
                File.WriteAllBytes(vault.Directory.VaultFile, s_old);
            }
        };

        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(vault.AddBobAsync);

        CollectionAssert.AreEqual(s_old, File.ReadAllBytes(vault.Directory.VaultFile));
        Assert.AreEqual(0, Directory.GetFiles(vault.Directory.Path, "*.tmp").Length);
    }

    [TestMethod]
    [DataRow(nameof(IStorage.WriteAsync))]
    [DataRow(nameof(IStorage.MoveAsync))]
    public async Task Save_StorageFails_KeepsOldStateAndCanBeRepeated(string failingCall)
    {
        await using SavingVault vault = await SavingVault.CreateAsync();
        byte[] before = File.ReadAllBytes(vault.Directory.VaultFile);
        string[] digests = DigestsOf(vault.Manager);
        vault.Recorder.BeforeCall = FailOn(failingCall);

        await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.RotateSeedAsync(AdminPassword.ToCharArray()));
        await Assert.ThrowsExceptionAsync<IOException>(vault.AddBobAsync);

        CollectionAssert.AreEqual(before, File.ReadAllBytes(vault.Directory.VaultFile));
        CollectionAssert.AreEqual(digests, DigestsOf(vault.Manager));
        Assert.AreEqual(0, vault.Manager.Users.Count);

        vault.Recorder.BeforeCall = null;
        await vault.AddBobAsync();
        Assert.AreEqual("bob", vault.Manager.Users.Single().UserId);
        using VaultManager bob = await VaultManager.LoadUvfVaultAsync(vault.Directory.Path, "bob's password".ToCharArray(), "bob");
        CollectionAssert.AreEqual(digests, DigestsOf(bob));
    }

    [TestMethod]
    public async Task Save_OnlyTheReplyIsLost_TakesOverTheNewState()
    {
        await using SavingVault vault = await SavingVault.CreateAsync();
        vault.Recorder.AfterCall = FailOn(nameof(IStorage.MoveAsync));

        await vault.Manager.RotateSeedAsync(AdminPassword.ToCharArray());

        vault.Recorder.AfterCall = null;
        Assert.AreEqual(2, vault.Manager.SeedDigests.Count);
        await vault.AddBobAsync();
    }

    [TestMethod]
    public async Task Save_ReplyLostAndStorageGone_HasToBeReopened()
    {
        await using SavingVault vault = await SavingVault.CreateAsync();
        bool isGone = false;
        vault.Recorder.AfterCall = member => isGone |= member == nameof(IStorage.MoveAsync);
        vault.Recorder.BeforeCall = _ => ThrowIf(isGone);
        vault.Recorder.AfterCall += _ => ThrowIf(isGone);

        await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.RotateSeedAsync(AdminPassword.ToCharArray()));

        Assert.AreEqual(1, vault.Manager.SeedDigests.Count);
        vault.Recorder.BeforeCall = null;
        vault.Recorder.AfterCall = null;
        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(vault.AddBobAsync);

        // The digests this object had are those of seeds that the new file still has.
        using VaultManager reopened = await VaultManager.LoadUvfVaultAsync(
            vault.Directory.Path, AdminPassword.ToCharArray(), pins: new SeedPins(vault.Manager.SeedDigests));
        Assert.AreEqual(2, reopened.SeedDigests.Count);
    }

    private static string[] DigestsOf(VaultManager vault) => vault.SeedDigests.Select(Convert.ToHexString).Order().ToArray();

    private static Action<string> FailOn(string failingCall) => member => ThrowIf(member == failingCall);

    private static void ThrowIf(bool condition)
    {
        if (condition)
        {
            throw new IOException("The storage failed.");
        }
    }

    private static async Task<(IStorage Storage, RecordingStorageProxy Recorder)> OpenStorageAsync(TempDirectory directory)
    {
        IStorage storage = RecordingStorageProxy.Wrap(
            await StorageFactory.CreateInitializedLocalStorageAsync(directory.Path), out RecordingStorageProxy recorder);
        return (storage, recorder);
    }

    /// <summary>An open vault without users, whose storage can fail.</summary>
    private sealed record SavingVault(TempDirectory Directory, VaultManager Manager, RecordingStorageProxy Recorder) : IAsyncDisposable
    {
        public static async Task<SavingVault> CreateAsync()
        {
            var directory = new TempDirectory();
            (IStorage storage, RecordingStorageProxy recorder) = await OpenStorageAsync(directory);
            return new SavingVault(
                directory, await VaultManager.CreateUvfVaultAsync(storage, AdminPassword.ToCharArray(), "/"), recorder);
        }

        public Task AddBobAsync() => Manager.AddUserAsync(AdminPassword.ToCharArray(), "bob", "bob's password".ToCharArray());

        public ValueTask DisposeAsync()
        {
            Manager.Dispose();
            Directory.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
