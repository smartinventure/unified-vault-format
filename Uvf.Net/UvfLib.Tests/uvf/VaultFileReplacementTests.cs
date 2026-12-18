using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Core.Jwe;
using UvfLib.Master;
using UvfLib.Tests.integration;

namespace UvfLib.Tests.Uvf;

/// <summary>Storages replace a file by deleting the old one and renaming the new one. Either step can fail.</summary>
[TestClass]
public class VaultFileReplacementTests
{
    [TestMethod]
    public async Task Save_MoveFailsAfterDeleting_FinishesTheMove()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        folder.FailAfterDeleting(firstSuccess: 2);

        await vault.RotateSeedAsync(VaultFolder.Admin);

        folder.AssertVaultIsThere();
        await AssertStoredAsync(folder, vault);
        Assert.AreEqual(0, folder.TemporaryFiles.Length);
    }

    [TestMethod]
    public async Task Save_EveryMoveFailsAfterDeleting_KeepsAndNamesTheTemporaryFile()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        folder.FailAfterDeleting(firstSuccess: int.MaxValue);

        var error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.RotateSeedAsync(VaultFolder.Admin));

        folder.AssertVaultIsThere();
        StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
        Assert.AreEqual(1, vault.SeedDigests.Count);

        // The next change finishes the save, but this object doesn't know the new seed.
        folder.Recorder.BeforeCall = null;
        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(() => vault.RotateSeedAsync(VaultFolder.Admin));
        using VaultManager reopened = await folder.LoadAsync();
        Assert.AreEqual(2, reopened.SeedDigests.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)] // the temporary file could still be deleted
    public async Task Save_CannotReadBackAfterDeleting_KeepsAndNamesTheTemporaryFile(bool failsOnlyToRead)
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        folder.FailAfterDeleting(
            firstSuccess: 2,
            onFailure: () => folder.Recorder.BeforeCall = member =>
            {
                if (!failsOnlyToRead || member == nameof(IStorage.TryGetFileInfoAsync))
                {
                    throw new IOException("The storage is gone.");
                }
            });

        var error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.RotateSeedAsync(VaultFolder.Admin));
        folder.Recorder.BeforeCall = null;

        folder.AssertVaultIsThere();
        StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
        using VaultManager reopened = await folder.LoadAsync();
        Assert.AreEqual(2, reopened.SeedDigests.Count);
    }

    [TestMethod]
    public async Task Save_CancelledWhileMoving_FinishesTheMove()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        using var cancellation = new CancellationTokenSource();
        folder.FailAfterDeleting(firstSuccess: 2, onFailure: () =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        });

        await vault.RotateSeedAsync(VaultFolder.Admin, cancellation.Token);

        folder.AssertVaultIsThere();
        await AssertStoredAsync(folder, vault);
    }

    [TestMethod]
    public async Task Save_CancelledBeforeMoving_ChangesNothing()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        byte[] before = File.ReadAllBytes(folder.VaultFile);
        using var cancellation = new CancellationTokenSource();
        folder.Recorder.AfterCall = member =>
        {
            if (member == nameof(IStorage.FlushToDiskAsync))
            {
                cancellation.Cancel();
            }
        };

        OperationCanceledException? error = null;
        try
        {
            await vault.RotateSeedAsync(VaultFolder.Admin, cancellation.Token);
        }
        catch (OperationCanceledException ex)
        {
            error = ex;
        }

        Assert.IsNotNull(error);
        folder.AssertVaultIsThere();
        CollectionAssert.AreEqual(before, File.ReadAllBytes(folder.VaultFile));
        Assert.AreEqual(0, folder.TemporaryFiles.Length);
    }

    [TestMethod]
    public async Task Save_VaultFileMissingAtTheComparison_KeepsTheTemporaryFileWithoutMovingIt()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        folder.Recorder.AfterCall = member =>
        {
            if (member == nameof(IStorage.FlushToDiskAsync))
            {
                File.Delete(folder.VaultFile);
            }
        };

        var error = await Assert.ThrowsExceptionAsync<IOException>(() => vault.RotateSeedAsync(VaultFolder.Admin));

        folder.AssertVaultIsThere();
        Assert.IsFalse(File.Exists(folder.VaultFile));
        StringAssert.Contains(error.Message, "outdated");
        StringAssert.Contains(error.Message, Path.GetFileName(folder.TemporaryFiles.Single()));
    }

    [TestMethod]
    public async Task Save_AnotherFileIsThereAfterTheMove_ThrowsAndAdoptsNothing()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        byte[] other = File.ReadAllBytes(folder.VaultFile);
        folder.Recorder.AfterCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync))
            {
                File.WriteAllBytes(folder.VaultFile, other);
            }
        };

        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(() => vault.RotateSeedAsync(VaultFolder.Admin));

        Assert.AreEqual(1, vault.SeedDigests.Count);
        folder.AssertVaultIsThere();
    }

    [TestMethod]
    public async Task Save_ReaderFinishesTheMove_Succeeds()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager vault = await folder.CreateVaultAsync();
        int seedsOfReader = 0;
        folder.FailAfterDeleting(firstSuccess: int.MaxValue, onFailure: () =>
        {
            using VaultManager reader = folder.LoadAsync().GetAwaiter().GetResult();
            seedsOfReader = reader.SeedDigests.Count;
            throw new FileNotFoundException("The temporary file is not there any more.");
        });
        folder.Recorder.ClearCalls();

        await vault.RotateSeedAsync(VaultFolder.Admin);

        Assert.AreEqual(2, seedsOfReader);
        folder.AssertVaultIsThere();
        await AssertStoredAsync(folder, vault);
        Assert.AreEqual(1, folder.Recorder.Calls.Count(call => call == nameof(IStorage.MoveAsync)), "Nothing may be moved again.");
    }

    [TestMethod]
    public async Task Save_TwoSaversAtOnce_OneIsRefused()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        using VaultManager first = await folder.CreateVaultAsync();
        await first.AddUserAsync(VaultFolder.Admin, "bob", VaultFolder.Bob);
        (IStorage storage, RecordingStorageProxy recorder) = await VaultFolder.OpenAnotherStorageAsync(folder.Path);
        using VaultManager second = await VaultManager.LoadUvfVaultAsync(storage, VaultFolder.Admin, "/");

        // The first one has compared. Before it moves, the second one writes its file, but compares only afterwards.
        using var firstMoves = new ManualResetEventSlim();
        using var secondHasWritten = new ManualResetEventSlim();
        using var firstIsDone = new ManualResetEventSlim();
        folder.Recorder.BeforeCall = member =>
        {
            if (member == nameof(IStorage.MoveAsync))
            {
                firstMoves.Set();
                secondHasWritten.Wait(TimeSpan.FromSeconds(20));
            }
        };
        bool isFlushed = false;
        recorder.AfterCall = member =>
        {
            isFlushed |= member == nameof(IStorage.FlushToDiskAsync);
            if (isFlushed && member == nameof(IStorage.CloseAsync) && !secondHasWritten.IsSet)
            {
                secondHasWritten.Set();
                firstIsDone.Wait(TimeSpan.FromSeconds(20));
            }
        };
        Task removing = Task.Run(async () =>
        {
            try
            {
                await first.RemoveUserAsync(VaultFolder.Admin, "bob");
            }
            finally
            {
                firstIsDone.Set();
            }
        });
        Task adding = Task.Run(async () =>
        {
            firstMoves.Wait(TimeSpan.FromSeconds(20));
            await second.AddUserAsync(VaultFolder.Admin, "anna", "anna's password".ToCharArray());
        });

        await Assert.ThrowsExceptionAsync<VaultFileChangedException>(() => adding);
        await removing;

        folder.AssertVaultIsThere();
        await AssertStoredAsync(folder, first);
        Assert.AreEqual(1, second.SeedDigests.Count);
        await Assert.ThrowsExceptionAsync<InvalidCredentialException>(() => folder.LoadAsync(VaultFolder.Bob));
    }

    // What the open vault writes now can be read by somebody who opens the stored file.
    private static async Task AssertStoredAsync(VaultFolder folder, VaultManager vault)
    {
        folder.Recorder.BeforeCall = null;
        await vault.WriteAllTextAsync("/after.txt", "after");
        using VaultManager reopened = await folder.LoadAsync(pins: new SeedPins(vault.SeedDigests));
        Assert.AreEqual(vault.SeedDigests.Count, reopened.SeedDigests.Count);
        Assert.AreEqual("after", await reopened.ReadAllTextAsync("/after.txt"));
    }
}
