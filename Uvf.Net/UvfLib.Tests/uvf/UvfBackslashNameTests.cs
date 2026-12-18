using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master.Decorators;
using UvfLib.Tests.integration;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.Uvf;

/// <summary>A backslash is an ordinary character in a name, except on Windows, where no name has one.</summary>
[TestClass]
public class UvfBackslashNameTests
{
    [TestInitialize]
    public void RequireFileSystemWithBackslashNames()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("Windows has no such names.");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeleteDirectoryAsync_NameWithBackslash_LeavesTheOtherDirectory(bool throughManager)
    {
        await using RecordedVault vault = await CreateWithDirectoryAsync("/a");
        await vault.Manager.CreateDirectoryAsync("/a/b");
        await vault.Manager.WriteAllBytesAsync("/a/b/keep", Content);
        await Decorator(vault).CreateDirectoryAsync("/a\\b");

        await (throughManager ? vault.Manager.DeleteDirectoryAsync("/a\\b") : Decorator(vault).DeleteDirectoryAsync("/a\\b"));

        CollectionAssert.AreEqual(
            new[] { "/a/", "/a/a.txt=0102030405", "/a/b/", "/a/b/keep=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
        VaultTree.AssertNoOrphans(vault);
    }

    [TestMethod]
    public async Task EveryKind_NameWithBackslash_IsOneEntry()
    {
        await using RecordedVault vault = await CreateWithDirectoryAsync("/a");
        UvfStorageDecorator storage = Decorator(vault);

        await vault.Manager.WriteAllBytesAsync("/a\\file", Content);
        await vault.Manager.CreateDirectoryAsync("/a\\dir");
        await vault.Manager.WriteAllBytesAsync("/a\\dir/x\\y", Content);
        await storage.CreateSymlinkAsync("/a\\link", "..\\target");

        CollectionAssert.AreEqual(
            new[] { "/a/", "/a/a.txt=0102030405", "/a\\dir/", "/a\\dir/x\\y=0102030405", "/a\\file=0102030405", "/a\\link -> ..\\target" },
            (await VaultTree.ReadAsync(vault)).ToArray());
        Assert.AreEqual("a\\file", (await vault.Manager.GetFileInfoAsync("/a\\file")).Filename);

        await vault.Manager.MoveAsync("/a\\file", "/b\\file", overwrite: false);
        await vault.Manager.MoveAsync("/a\\dir", "/b\\dir", overwrite: false);
        await vault.Manager.MoveAsync("/a\\link", "/b\\link", overwrite: false);
        await vault.Manager.DeleteFileAsync("/b\\file");
        await vault.Manager.DeleteDirectoryAsync("/b\\dir");
        await vault.Manager.DeleteFileAsync("/b\\link");

        CollectionAssert.AreEqual(new[] { "/a/", "/a/a.txt=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
        VaultTree.AssertNoOrphans(vault);
    }

    [TestMethod]
    public async Task MoveAsync_DirectoryIntoNameThatStartsLikeIt_Moves()
    {
        await using RecordedVault vault = await CreateWithDirectoryAsync("/a");

        await vault.Manager.MoveAsync("/a", "/a\\b", overwrite: false);

        CollectionAssert.AreEqual(new[] { "/a\\b/", "/a\\b/a.txt=0102030405" }, (await VaultTree.ReadAsync(vault)).ToArray());
    }
}
