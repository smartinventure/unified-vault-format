using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master;
using UvfLib.Master.Common;
using UvfLib.Tests.integration;

namespace UvfLib.Tests.Uvf;

/// <summary>A damaged vault.uvf is no reason to delete the complete file of a save that failed.</summary>
[TestClass]
public class DamagedVaultFileTests
{
    [TestMethod]
    [DataRow(0, true)]
    [DataRow(100, true)]
    [DataRow(100, false)] // the storage reports success, but has copied only a part
    public async Task Save_MoveLeavesDamagedFile_KeepsAndNamesTheTemporaryFile(int length, bool isErrorReported)
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        DamageWhenMoving(folder, length, isErrorReported);

        var error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.RotateSeedAsync(VaultFolder.Admin));

        AssertOnlyTheTemporaryFileOpens(folder, error, length);
        Assert.AreEqual(1, vault.SeedDigests.Count);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(100)]
    public async Task CreateUvfVault_MoveLeavesDamagedFile_KeepsAndNamesTheTemporaryFile(int length)
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        DamageWhenMoving(folder, length, isErrorReported: true);

        var error = await Assert.ThrowsExceptionAsync<IOException>(folder.CreateVaultAsync);

        AssertOnlyTheTemporaryFileOpens(folder, error, length);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(100)]
    public async Task Save_DamagedAtTheComparison_KeepsTheTemporaryFileAndWarns(int length)
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        folder.Recorder.AfterCall = member =>
        {
            if (member == nameof(IStorage.FlushToDiskAsync))
            {
                File.WriteAllBytes(folder.VaultFile, new byte[length]);
            }
        };

        var error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.RotateSeedAsync(VaultFolder.Admin));

        AssertOnlyTheTemporaryFileOpens(folder, error, length);
        StringAssert.Contains(error.Message, "outdated");
    }

    [TestMethod]
    public async Task Save_CancelledWhileAnotherSaverMoves_KeepsTheTemporaryFileAndWarns()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        using var cancellation = new CancellationTokenSource();
        using var waits = new SemaphoreSlim(0);
        Task rotating;
        using (await new VaultFileStore(folder.Storage, "/").LockAsync(CancellationToken.None))
        {
            bool isFlushed = false;
            folder.Recorder.AfterCall = member =>
            {
                isFlushed |= member == nameof(IStorage.FlushToDiskAsync);
                if (isFlushed && member == nameof(IStorage.CloseAsync))
                {
                    waits.Release();
                }
            };
            rotating = vault.RotateSeedAsync(VaultFolder.Admin, cancellation.Token);
            Assert.IsTrue(await waits.WaitAsync(TimeSpan.FromSeconds(20))); // written
            Assert.IsTrue(await waits.WaitAsync(TimeSpan.FromSeconds(20))); // read back
            await Task.Delay(200);
            File.Delete(folder.VaultFile);
            cancellation.Cancel();

            var error = await Assert.ThrowsExceptionAsync<IOException>(() => rotating);

            StringAssert.Contains(error.Message, "outdated");
            StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
        }

        folder.AssertVaultIsThere();
    }

    private static void DamageWhenMoving(VaultFolder folder, int length, bool isErrorReported)
    {
        string temporaryFile = "";
        byte[] content = [];
        folder.Recorder.BeforeCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync))
            {
                temporaryFile = folder.TemporaryFiles.Single();
                content = File.ReadAllBytes(temporaryFile);
                if (isErrorReported)
                {
                    File.WriteAllBytes(folder.VaultFile, content[..length]);
                    throw new IOException("The connection was lost.");
                }
            }
        };
        folder.Recorder.AfterCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync))
            {
                File.WriteAllBytes(folder.VaultFile, content[..length]);
                File.WriteAllBytes(temporaryFile, content);
            }
        };
    }

    private static void AssertOnlyTheTemporaryFileOpens(VaultFolder folder, IOException error, int length)
    {
        folder.AssertVaultIsThere();
        Assert.AreEqual(length, new FileInfo(folder.VaultFile).Length, "The damaged file must not be overwritten.");
        StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
    }
}
