using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using StorageLib.Connectors;
using UvfLib.Master;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// A storage that is stricter than a local disk: it does not delete folders that are not empty, and reports an error for
/// a file that is missing already. SFTP servers behave like that.
/// </summary>
[TestClass]
public class UvfLayoutOnOtherStorageTests
{
    [TestMethod]
    [DataRow("/dir", "/moved")]
    [DataRow("/dir", null)]
    [DataRow(null, "/moved")]
    [DataRow(null, null)]
    public async Task DirectoryTree_OnMemoryStorage_IsMovedAndDeletedCompletely(string? source, string? target)
    {
        source ??= "/" + new string('s', 200);
        target ??= "/" + new string('t', 200);
        using var storage = new MemoryStorage();
        await storage.InitializeAsync("memory://", "/");
        using VaultManager vault = await VaultManager.CreateUvfVaultAsync(storage, "memory-pass-123".ToCharArray(), VaultManager.StorageRoot);
        string[] shards = await ShardsAsync(storage);
        foreach (string directory in new[] { source, source + "/inner", source + source, target })
        {
            await vault.CreateDirectoryAsync(directory);
            await CreateFileAsync(vault, directory + "/file");
        }

        await vault.DeleteFileAsync(target + "/file");
        await vault.MoveAsync(source, target, overwrite: true);

        Assert.IsTrue(await vault.FileExistsAsync(target + source + "/file"));
        Assert.AreEqual(target[1..], (await vault.ListDirectoryAsync("/")).Single().Filename);

        await vault.DeleteDirectoryAsync(target);

        Assert.AreEqual(0, (await vault.ListDirectoryAsync("/")).Count());
        CollectionAssert.AreEquivalent(shards, await ShardsAsync(storage));
    }

    private static async Task CreateFileAsync(VaultManager vault, string path)
    {
        IntPtr handle = await vault.EncryptingStorage.OpenAsync(path, OpenFlags.Create | OpenFlags.ReadWrite);
        await vault.EncryptingStorage.CloseAsync(path, handle);
    }

    /// <summary>The d/XX folders with a content directory in them.</summary>
    private static async Task<string[]> ShardsAsync(MemoryStorage storage)
    {
        var used = new List<string>();
        foreach (var shard in await storage.ReadDirAsync("/d"))
        {
            if ((await storage.ReadDirAsync("/d/" + shard.Filename)).Any())
            {
                used.Add(shard.Filename);
            }
        }

        return used.ToArray();
    }
}
