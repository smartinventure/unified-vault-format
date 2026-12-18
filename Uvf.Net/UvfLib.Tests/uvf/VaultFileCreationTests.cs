using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>Creating a vault never takes the place of another one, and reports an error only if there is none.</summary>
[TestClass]
public class VaultFileCreationTests
{
    [TestMethod]
    public async Task CreateUvfVault_VaultExists_WritesNothing()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        (await folder.CreateVaultAsync()).Dispose();
        folder.Recorder.ClearCalls();

        await Assert.ThrowsExceptionAsync<VaultExistsException>(folder.CreateVaultAsync);

        CollectionAssert.DoesNotContain(folder.Recorder.Calls, nameof(IStorage.OpenAsync));
        CollectionAssert.DoesNotContain(folder.Recorder.Calls, nameof(IStorage.MoveAsync));
        folder.AssertVaultIsThere();
    }

    [TestMethod]
    public async Task CreateUvfVault_FileOfAnInterruptedSave_ThrowsAndNamesIt()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        (await folder.CreateVaultAsync()).Dispose();
        string temporaryFile = folder.AddTemporaryFile(File.ReadAllBytes(folder.VaultFile));
        File.Delete(folder.VaultFile);

        var error = await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        StringAssert.Contains(error.Message, Path.GetFileName(temporaryFile));
        Assert.IsFalse(File.Exists(folder.VaultFile));
        folder.AssertVaultIsThere();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CreateUvfVault_IncompleteFile_SaysWhatCanBeDone(bool hasCompleteOne)
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        (await folder.CreateVaultAsync()).Dispose();
        byte[] content = File.ReadAllBytes(folder.VaultFile);
        File.Delete(folder.VaultFile);
        string incomplete = folder.AddTemporaryFile(content[..100]);
        if (hasCompleteOne)
        {
            folder.AddTemporaryFile(content);
        }

        var error = await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        StringAssert.Contains(error.Message, Path.GetFileName(incomplete));
        Assert.AreEqual(!hasCompleteOne, error.Message.Contains("they can be deleted", StringComparison.Ordinal));
        Assert.AreEqual(hasCompleteOne, error.Message.Contains("can bring back a removed user", StringComparison.Ordinal));
        Assert.AreEqual(hasCompleteOne ? 2 : 1, folder.TemporaryFiles.Length);
    }

    [TestMethod]
    public async Task CreateUvfVault_OnlyTheReplyIsLost_Succeeds()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        folder.Recorder.AfterCall = member => ThrowIf(member == nameof(IStorage.MoveAsync));

        using VaultManager vault = await folder.CreateVaultAsync();

        Assert.AreEqual(1, vault.SeedDigests.Count);
        folder.AssertVaultIsThere();
    }

    [TestMethod]
    public async Task CreateUvfVault_MoveFails_CanBeLoaded()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        folder.Recorder.BeforeCall = member => ThrowIf(member == nameof(IStorage.MoveAsync));

        var error = await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
        using VaultManager vault = await folder.LoadAsync();
    }

    [TestMethod]
    public async Task CreateUvfVault_WritingFails_LeavesNothing()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        folder.Recorder.BeforeCall = member => ThrowIf(member == nameof(IStorage.FlushToDiskAsync));

        await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        Assert.AreEqual(0, Directory.GetFileSystemEntries(folder.Path).Length);
    }

    [TestMethod]
    public async Task CreateUvfVault_RootDirectoryFails_SaysThatItCanBeLoaded()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        folder.Recorder.BeforeCall = member => ThrowIf(member == nameof(IStorage.CreateDirectoryAsync));

        var error = await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        StringAssert.Contains(error.Message, "The vault was created");
        using VaultManager vault = await folder.LoadAsync();
        await vault.WriteAllTextAsync("/file.txt", "content");
        Assert.AreEqual("content", await vault.ReadAllTextAsync("/file.txt"));
    }

    private static void ThrowIf(bool condition)
    {
        if (condition)
        {
            throw new IOException("The storage failed.");
        }
    }
}
