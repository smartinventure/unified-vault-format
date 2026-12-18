using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Master.Decorators;
using UvfLib.Tests.integration;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.Uvf;

/// <summary>How entries of a UVF vault are stored, with names of any length, and what does not count as an entry.</summary>
[TestClass]
public class UvfLayoutTests
{
    private const int Threshold = 220;
    private const string Target = "some/target";

    [TestMethod]
    [DataRow(1)]
    [DataRow(131)]
    [DataRow(132)]
    [DataRow(146)]
    [DataRow(147)]
    [DataRow(200)]
    [DataRow(255)]
    public async Task EveryKind_NameOfAnyLength_IsCreatedListedReadRenamedAndDeleted(int length)
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        UvfStorageDecorator storage = Decorator(vault);
        SortedSet<string> empty = Snapshot(vault);
        string file = Name('f', length), directory = Name('d', length), link = Name('l', length);
        string newFile = Name('F', length), newDirectory = Name('D', length), newLink = Name('L', length);

        await vault.Manager.WriteAllBytesAsync(file, Content);
        await vault.Manager.CreateDirectoryAsync(directory);
        await vault.Manager.WriteAllBytesAsync(directory + file, Content);
        await storage.CreateSymlinkAsync(link, Target);
        await AssertTreeAsync(vault, $"{directory}/", $"{directory}{file}=0102030405", $"{file}=0102030405", $"{link} -> {Target}");
        AssertStoredNamesFit(vault);

        await vault.Manager.MoveAsync(file, newFile, overwrite: false);
        await vault.Manager.MoveAsync(directory, newDirectory, overwrite: false);
        await vault.Manager.MoveAsync(link, newLink, overwrite: false);
        await AssertTreeAsync(
            vault, $"{newDirectory}/", $"{newDirectory}{file}=0102030405", $"{newFile}=0102030405", $"{newLink} -> {Target}");
        AssertStoredNamesFit(vault);

        await vault.Manager.DeleteFileAsync(newFile);
        await vault.Manager.DeleteDirectoryAsync(newDirectory);
        await vault.Manager.DeleteFileAsync(newLink);
        AssertUnchanged(empty, vault, ignoreEmptyShards: true);
    }

    /// <summary>The length counts in bytes; this name has 255 of them in 85 characters.</summary>
    [TestMethod]
    public async Task WriteAllBytesAsync_LongNameOfMultiByteCharacters_IsListed()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        string path = "/" + new string('€', 85);

        await vault.Manager.WriteAllBytesAsync(path, Content);

        await AssertTreeAsync(vault, path + "=0102030405");
        AssertStoredNamesFit(vault);
    }

    [TestMethod]
    public async Task GetFileInfoAsync_LongName_HasNameAndSize()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        string path = Name('f', 200);
        await vault.Manager.WriteAllBytesAsync(path, Content);

        FileObject info = await vault.Manager.GetFileInfoAsync(path);

        Assert.AreEqual(path[1..], info.Filename);
        Assert.AreEqual(Content.Length, info.Size);
        Assert.IsFalse(info.IsDirectory);
    }

    [TestMethod]
    [DataRow("/x.y", "/z")]
    [DataRow("/z", "/x.y")]
    public async Task DirectoryAndFile_WithAndWithoutExtension_BehaveLikeAnyOther(string directory, string file)
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        await vault.Manager.CreateDirectoryAsync(directory);
        await vault.Manager.WriteAllBytesAsync(file, Content);
        await vault.Manager.WriteAllBytesAsync(directory + "/in", Content);

        await AssertTreeAsync(vault, $"{directory}/", $"{directory}/in=0102030405", $"{file}=0102030405");
        Assert.IsFalse(await vault.Manager.FileExistsAsync(directory));
        Assert.IsFalse(await vault.Manager.DirectoryExistsAsync(file));

        await vault.Manager.DeleteDirectoryAsync(directory);
        await AssertTreeAsync(vault, $"{file}=0102030405");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Folder_WithBothOrNeitherMetadataFile_IsNoEntry(bool hasBoth)
    {
        await using RecordedVault vault = await CreateWithDirectoryAsync("/dir");
        await Decorator(vault).CreateSymlinkAsync("/link", Target);
        string folder = Path.GetDirectoryName(ReferenceDirUvf(vault))!;
        if (hasBoth)
        {
            File.Copy(vault.PhysicalFiles().Single(path => Path.GetFileName(path) == "symlink.uvf"), Path.Combine(folder, "symlink.uvf"));
        }
        else
        {
            File.Delete(Path.Combine(folder, "dir.uvf"));
        }

        await AssertTreeAsync(vault, $"/link -> {Target}");
        Assert.IsFalse(await vault.Manager.DirectoryExistsAsync("/dir"));
        Assert.IsFalse(await vault.Manager.FileExistsAsync("/dir"));
        Assert.IsFalse(await Decorator(vault).IsSymlinkAsync("/dir"));
        Assert.IsFalse(await vault.Manager.FileExistsAsync("/dir/a.txt"));
        Assert.IsNull(await vault.Manager.EncryptingStorage.TryGetFileInfoAsync("/dir"));
        await Assert.ThrowsExceptionAsync<IOException>(() => vault.Manager.ReadAllBytesAsync("/dir/a.txt"));
        await AssertThrowsIOExceptionAsync(() => vault.Manager.ListDirectoryAsync("/dir"));
    }

    /// <summary>For recovery, every directory holds a copy of its own metadata, also the root (vault-metadata/README.md).</summary>
    [TestMethod]
    public async Task CreateUvfVault_RootContentDirectory_HasItsDirUvf()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);

        Assert.IsTrue(File.Exists(Path.Combine(VaultTree.ContentDirectories(vault).Single(), "dir.uvf")));
    }

    [TestMethod]
    public async Task DeleteDirectoryAsync_NestedDirectories_LeavesNoContentDirectories()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        SortedSet<string> empty = Snapshot(vault);
        foreach (string path in new[] { "/a", "/a/b", "/a/b/c", Name('n', 200), Name('n', 200) + "/d" })
        {
            await vault.Manager.CreateDirectoryAsync(path);
            await vault.Manager.WriteAllBytesAsync(path + "/file", Content);
            await vault.Manager.WriteAllBytesAsync(path + Name('f', 200), Content);
            await Decorator(vault).CreateSymlinkAsync(path + "/link", Target);
        }

        await vault.Manager.DeleteDirectoryAsync("/a");
        await vault.Manager.DeleteDirectoryAsync(Name('n', 200));

        AssertUnchanged(empty, vault, ignoreEmptyShards: true);
    }

    /// <summary>A copied dir.uvf makes a directory contain itself. Deleting it must end, and must not reach its parents.</summary>
    [TestMethod]
    public async Task DeleteDirectoryAsync_DirUvfOfAParentInside_LeavesTheParent()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        await vault.Manager.CreateDirectoryAsync("/top");
        await vault.Manager.WriteAllBytesAsync("/top/keep", Content);
        string top = ReferenceDirUvf(vault);
        byte[] root = File.ReadAllBytes(Directory.GetFiles(Path.GetDirectoryName(Path.GetDirectoryName(top)!)!, "dir.uvf").Single());
        foreach ((string name, byte[] copied) in new[] { ("/top/parent", File.ReadAllBytes(top)), ("/top/root", root) })
        {
            string[] before = vault.PhysicalFiles();
            await vault.Manager.CreateDirectoryAsync(name);
            string reference = vault.PhysicalFiles().Except(before).Single(path => Path.GetDirectoryName(path)!.EndsWith(".uvf", StringComparison.Ordinal));
            File.WriteAllBytes(reference, copied);

            await vault.Manager.DeleteDirectoryAsync(name);

            CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/top/keep"));
            Assert.AreEqual(1, (await vault.Manager.ListDirectoryAsync("/top")).Count());
        }
    }

    /// <summary>The same for the temporary file of an interrupted deletion, which names a content directory to delete.</summary>
    [TestMethod]
    public async Task LeftoverFolder_TemporaryFileWithDirUvfOfTheRoot_LeavesTheRoot()
    {
        await using RecordedVault vault = await CreateWithDirectoryAsync("/dir");
        string folder = Path.GetDirectoryName(ReferenceDirUvf(vault))!;
        string root = Path.GetDirectoryName(folder)!;
        Directory.Delete(Path.GetDirectoryName(vault.PhysicalFiles().Single(IsContent))!, recursive: true);
        File.Delete(Path.Combine(folder, "dir.uvf"));
        File.Copy(Path.Combine(root, "dir.uvf"), Path.Combine(folder, $"dir.uvf.{Guid.NewGuid():N}.tmp"));

        await vault.Manager.DeleteDirectoryAsync("/dir");

        Assert.IsTrue(File.Exists(Path.Combine(root, "dir.uvf")));
        Assert.IsFalse(Directory.Exists(folder));
    }

    /// <summary>The second one must not delete the sidecar that the first one needs.</summary>
    [TestMethod]
    public async Task WriteAndDelete_SameLongNameAtOnce_NeverLeaveAFileWithoutName()
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        string path = Name('r', 200);
        for (int round = 0; round < 100; round++)
        {
            await vault.Manager.WriteAllBytesAsync(path, Content);

            await Task.WhenAll(
                Task.Run(() => vault.Manager.DeleteFileAsync(path)),
                Task.Run(() => vault.Manager.WriteAllBytesAsync(path, Content)));

            Assert.AreEqual(
                await vault.Manager.FileExistsAsync(path), (await vault.Manager.ListDirectoryAsync("/")).Any(), $"Round {round}");
        }
    }

    private static string Name(char letter, int length) => "/" + new string(letter, length);

    private static async Task AssertTreeAsync(RecordedVault vault, params string[] expected)
        => CollectionAssert.AreEqual(expected.OrderBy(entry => entry, StringComparer.Ordinal).ToArray(), (await VaultTree.ReadAsync(vault)).ToArray());

    private static void AssertStoredNamesFit(RecordedVault vault)
    {
        foreach (string path in vault.PhysicalFiles().Concat(vault.PhysicalFolders()))
        {
            Assert.IsTrue(Path.GetFileName(path).Length <= Threshold, path);
        }

        VaultTree.AssertNoOrphans(vault);
    }
}
