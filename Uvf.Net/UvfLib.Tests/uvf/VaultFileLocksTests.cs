using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Api;
using UvfLib.Master;
using UvfLib.Master.Common;

namespace UvfLib.Tests.Uvf;

[TestClass]
public class VaultFileLocksTests
{
    [TestMethod]
    public async Task Save_OpenVaultAndStaticCall_WaitForTheSameLock()
    {
        using VaultFolder folder = await VaultFolder.CreateAsync();
        (await folder.CreateVaultAsync()).Dispose();
        using VaultManager open = await folder.LoadAsync();
        IStorage storage = await StorageFactory.CreateInitializedLocalStorageAsync(folder.Path + Path.DirectorySeparatorChar);
        Task rotating;
        Task adding;
        using (await new VaultFileStore(storage, "/").LockAsync(CancellationToken.None))
        {
            rotating = open.RotateSeedAsync(VaultFolder.Admin);
            adding = VaultManager.AddUserToVaultAsync(folder.Path, VaultFolder.Admin, "bob", VaultFolder.Bob);
            await WaitForAsync(() => folder.TemporaryFiles.Length == 2); // both are written and now wait
            await Task.Delay(200);
            Assert.IsFalse(rotating.IsCompleted || adding.IsCompleted);
        }

        // Both started from the same version, so the second one has to be refused.
        await Task.WhenAll(IgnoreErrorsOf(rotating), IgnoreErrorsOf(adding));
        Task refused = rotating.IsFaulted ? rotating : adding;
        Assert.IsTrue(rotating.IsFaulted != adding.IsFaulted);
        Assert.IsInstanceOfType<VaultFileChangedException>(refused.Exception!.InnerException);
        using VaultManager stored = await folder.LoadAsync();
        Assert.AreEqual(rotating.IsFaulted ? 1 : 2, stored.SeedDigests.Count);
        Assert.AreEqual(stored.SeedDigests.Count, open.SeedDigests.Count);
        Assert.AreEqual(adding.IsFaulted ? 0 : 1, stored.Users.Count);
    }

    private static async Task IgnoreErrorsOf(Task task) => await Task.WhenAny(task);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.IsTrue(condition());
    }
}
