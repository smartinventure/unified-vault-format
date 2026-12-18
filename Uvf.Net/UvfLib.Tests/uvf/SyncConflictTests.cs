using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Uvf;
using UvfLib.Tests.integration;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// Entries a sync service renamed, and entries stored under an overlong name by someone who does not know name
/// shortening (file-name-shortening/README.md, "Sync Conflicts" and "Canonical form").
/// </summary>
[TestClass]
public class SyncConflictTests
{
    private const string Suffix = " (conflicted copy)";
    // Encrypted longer than the threshold (220), but still a possible file name (255).
    private static readonly string LongName = new('a', 160);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadDir_ConflictingCopy_GetsItsOwnSidecarAndIsThenRenamed(bool isDirectory)
    {
        await using RecordedVault vault = await CreateAsync(isDirectory);
        string node = Node(vault);
        string original = File.ReadAllText(SidecarOf(node));
        Copy(node, node.Replace(".uvf", Suffix + ".uvf", StringComparison.Ordinal));
        string expectedName = original.Replace(".uvf", Suffix + ".uvf", StringComparison.Ordinal);
        string expected = Path.Combine(Path.GetDirectoryName(node)!, NameShortening.NameHash(expectedName) + ".shortened.uvf");
        vault.Recorder.ClearCalls();

        string[] names = await NamesAsync(vault);

        // The new name cannot be decrypted, as after a conflict of a short name: choosing a new one is up to the user.
        CollectionAssert.AreEqual(new[] { LongName }, names);
        Assert.IsTrue(Path.Exists(expected) && Path.Exists(node));
        Assert.AreEqual(expectedName, File.ReadAllText(SidecarOf(expected)));
        Assert.AreEqual(original, File.ReadAllText(SidecarOf(node)));
        Assert.IsFalse(vault.PhysicalFiles().Concat(vault.PhysicalFolders()).Any(path => path.Contains(Suffix, StringComparison.Ordinal)));

        List<string> changes = vault.Recorder.Changes;
        StringAssert.EndsWith(changes[0], Path.GetFileName(SidecarOf(expected)));
        Assert.IsTrue(changes.FindIndex(change => change.StartsWith(nameof(IStorage.MoveAsync), StringComparison.Ordinal)) > 0);

        vault.Recorder.ClearCalls();
        await NamesAsync(vault);
        Assert.AreEqual(0, vault.Recorder.Changes.Count, "Done once only.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadDir_OverlongStoredName_IsShortenedAndListed(bool isDirectory)
    {
        await using RecordedVault vault = await CreateAsync(isDirectory);
        string node = Node(vault);
        Unshorten(node);

        CollectionAssert.AreEqual(new[] { LongName }, await NamesAsync(vault));

        Assert.IsTrue(Path.Exists(node));
        VaultTree.AssertNoOrphans(vault);
        await AssertReadableAsync(vault, isDirectory);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadDir_OverlongNameWhoseShortFormExists_KeepsBothAndHidesTheOverlongOne(bool isDirectory)
    {
        await using RecordedVault vault = await CreateAsync(isDirectory);
        string node = Node(vault);
        string overlong = Path.Combine(Path.GetDirectoryName(node)!, File.ReadAllText(SidecarOf(node)));
        Copy(node, overlong);
        var before = Snapshot(vault);

        CollectionAssert.AreEqual(new[] { LongName }, await NamesAsync(vault));

        AssertUnchanged(before, vault);
        await AssertReadableAsync(vault, isDirectory);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadDir_ConflictsOnReadOnlyStorage_AreHidden(bool isDirectory)
    {
        await using RecordedVault vault = await CreateAsync(isDirectory);
        await vault.Manager.WriteAllBytesAsync("/short", Content);
        string node = Node(vault);
        Copy(node, node.Replace(".uvf", Suffix + ".uvf", StringComparison.Ordinal));
        Unshorten(node);
        vault.Recorder.BeforeCall = name =>
        {
            if (name is nameof(IStorage.WriteAsync) or nameof(IStorage.MoveAsync) or nameof(IStorage.CreateDirectoryAsync))
            {
                throw new UnauthorizedAccessException("The storage is read-only.");
            }
        };

        CollectionAssert.AreEqual(new[] { "short" }, await NamesAsync(vault));

        vault.Recorder.BeforeCall = null;
        CollectionAssert.AreEquivalent(new[] { "short", LongName }, await NamesAsync(vault));
    }

    private static async Task<RecordedVault> CreateAsync(bool isDirectory)
    {
        if (isDirectory)
        {
            return await CreateWithDirectoryAsync("/" + LongName);
        }

        RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        await vault.Manager.WriteAllBytesAsync("/" + LongName, Content);
        return vault;
    }

    private static async Task AssertReadableAsync(RecordedVault vault, bool isDirectory)
        => CollectionAssert.AreEqual(Content, await vault.Manager.ReadAllBytesAsync("/" + LongName + (isDirectory ? "/a.txt" : string.Empty)));

    private static async Task<string[]> NamesAsync(RecordedVault vault)
        => (await vault.Manager.ListDirectoryAsync("/")).Select(entry => entry.Filename).ToArray();

    private static string Node(RecordedVault vault) => vault.PhysicalFiles().Concat(vault.PhysicalFolders())
        .Single(path => path.EndsWith(".shortened.uvf", StringComparison.Ordinal));

    private static string SidecarOf(string node) => node.Replace(".shortened", ".original", StringComparison.Ordinal);

    /// <summary>Stores the node under its own name, as an application without name shortening does.</summary>
    private static void Unshorten(string node)
    {
        string sidecar = SidecarOf(node);
        string overlong = Path.Combine(Path.GetDirectoryName(node)!, File.ReadAllText(sidecar));
        if (Directory.Exists(node))
        {
            Directory.Move(node, overlong);
        }
        else
        {
            File.Move(node, overlong);
        }

        File.Delete(sidecar);
    }

    private static void Copy(string source, string target)
    {
        if (File.Exists(source))
        {
            File.Copy(source, target);
            return;
        }

        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }
}
