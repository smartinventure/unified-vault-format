using Microsoft.VisualStudio.TestTools.UnitTesting;
using StorageLib.Abstractions;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using UvfLib.Tests.integration;
using static UvfLib.Tests.integration.StoredEntries;

namespace UvfLib.Tests.Uvf;

/// <summary>Sidecars come from the storage: one that does not prove its name hides its own entry only.</summary>
[TestClass]
public class UvfSidecarTests
{
    private static readonly string First = new('a', 200);
    private static readonly string Second = new('b', 200);

    [TestMethod]
    [DataRow("missing")]
    [DataRow("empty")]
    [DataRow("invalid UTF-8")]
    [DataRow("other name")]
    [DataRow("trailing byte")]
    [DataRow("folder")]
    [DataRow("huge")]
    public async Task ReadDir_UnusableSidecar_HidesOnlyItsEntry(string damage)
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        Damage(await SidecarOfAsync(vault, First), damage);

        // The vault is opened again, so that nothing is cached.
        CollectionAssert.AreEquivalent(new[] { Second, "short" }, await NamesInNewVaultAsync(vault));
    }

    /// <summary>Both names decrypt, so only the check of the hash shows it.</summary>
    [TestMethod]
    public async Task ReadDir_SwappedSidecars_HidesBothEntries()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        string first = await SidecarOfAsync(vault, First), second = await SidecarOfAsync(vault, Second);
        byte[] content = File.ReadAllBytes(first);
        File.Copy(second, first, overwrite: true);
        File.WriteAllBytes(second, content);

        CollectionAssert.AreEquivalent(new[] { "short" }, await NamesInNewVaultAsync(vault));
    }

    [TestMethod]
    public async Task ReadDir_SidecarWithNameThatIsNotLong_HidesTheEntry()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        string shortFile = vault.PhysicalFiles().Single(path => IsContent(path) && !IsShortenedOrSidecar(path));
        string hash = NameShortening.NameHash(Path.GetFileName(shortFile));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(shortFile)!, hash + ".original.uvf"), Path.GetFileName(shortFile));
        File.Move(shortFile, Path.Combine(Path.GetDirectoryName(shortFile)!, hash + ".shortened.uvf"));

        CollectionAssert.AreEquivalent(new[] { First, Second }, await NamesInNewVaultAsync(vault));
    }

    [TestMethod]
    public async Task ReadDir_HugeSidecar_IsNotRead()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        string sidecar = await SidecarOfAsync(vault, First);
        Damage(sidecar, "huge");
        var opened = new List<string>();
        vault.Recorder.BeforePath = (call, path) =>
        {
            if (call == nameof(IStorage.OpenAsync))
            {
                opened.Add(Path.GetFileName(path));
            }
        };

        await vault.Manager.ListDirectoryAsync("/");

        CollectionAssert.DoesNotContain(opened, Path.GetFileName(sidecar));
    }

    [TestMethod]
    public async Task ReadDir_SidecarDeletedByAnotherClient_HidesTheEntryAlsoIfTheNameIsCached()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        await vault.Manager.ListDirectoryAsync("/");

        File.Delete(await SidecarOfAsync(vault, First));

        CollectionAssert.AreEquivalent(
            new[] { Second, "short" }, (await vault.Manager.ListDirectoryAsync("/")).Select(entry => entry.Filename).ToArray());
    }

    [TestMethod]
    public async Task WriteAllBytes_DamagedSidecarOfAnExistingFile_RepairsIt()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        Damage(await SidecarOfAsync(vault, First), "invalid UTF-8");

        await vault.Manager.WriteAllBytesAsync("/" + First, Content);

        CollectionAssert.AreEquivalent(new[] { First, Second, "short" }, await NamesInNewVaultAsync(vault));
    }

    [TestMethod]
    public async Task ReadDir_OrphanedSidecarAndItsConflictingCopy_AreHidden()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        string sidecar = await SidecarOfAsync(vault, First);
        File.Copy(sidecar, sidecar.Replace(".original", ".original (conflicted copy)", StringComparison.Ordinal));
        File.Delete(sidecar.Replace(".original", ".shortened", StringComparison.Ordinal));

        CollectionAssert.AreEquivalent(new[] { Second, "short" }, await NamesInNewVaultAsync(vault));
    }

    [TestMethod]
    public async Task ReadDir_StorageErrorWhileReadingASidecar_Throws()
    {
        await using RecordedVault vault = await CreateWithTwoLongNamesAsync();
        string sidecar = Path.GetFileName(await SidecarOfAsync(vault, First));
        await using RecordedVault other = await vault.OpenAgainAsync();
        other.Recorder.BeforePath = (call, path) =>
        {
            if (Path.GetFileName(path) == sidecar)
            {
                throw new IOException("The storage does not answer.");
            }
        };

        await Assert.ThrowsExceptionAsync<IOException>(() => other.Manager.ListDirectoryAsync("/"));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(-1)]
    public async Task ReadDir_ShorteningOff_ShortenedNamesAreOrdinaryOnes(int? threshold)
    {
        await using RecordedVault vault = await RecordedVault.CreateAsync(
            TestVaultFormat.Uvf, UvfVaultOptions.Default with { NameShorteningThreshold = threshold });
        await vault.Manager.WriteAllBytesAsync("/short", Content);
        string stored = vault.PhysicalFiles().Single(IsContent);
        string folder = Path.GetDirectoryName(stored)!;
        string name = Path.GetFileName(stored);
        string hash = NameShortening.NameHash(name);
        File.Copy(stored, Path.Combine(folder, hash + ".shortened.uvf"));
        File.WriteAllText(Path.Combine(folder, hash + ".original.uvf"), name);
        string[] before = vault.PhysicalFiles();
        vault.Recorder.ClearCalls();

        // They are just names that cannot be decrypted.
        CollectionAssert.AreEqual(new[] { "short" }, (await vault.Manager.ListDirectoryAsync("/")).Select(entry => entry.Filename).ToArray());
        CollectionAssert.DoesNotContain(vault.Recorder.Calls, nameof(IStorage.OpenAsync));
        CollectionAssert.AreEquivalent(before, vault.PhysicalFiles());
    }

    private static void Damage(string sidecar, string damage)
    {
        byte[] content = File.ReadAllBytes(sidecar);
        switch (damage)
        {
            case "missing":
                File.Delete(sidecar);
                break;
            case "empty":
                File.WriteAllBytes(sidecar, Array.Empty<byte>());
                break;
            case "invalid UTF-8":
                content[0] = 0xFF;
                File.WriteAllBytes(sidecar, content);
                break;
            case "other name":
                File.WriteAllText(sidecar, new string('x', 250) + ".uvf");
                break;
            case "trailing byte":
                File.WriteAllBytes(sidecar, content.Append((byte)'\n').ToArray());
                break;
            case "folder":
                File.Delete(sidecar);
                Directory.CreateDirectory(sidecar);
                break;
            case "huge":
                using (FileStream file = File.OpenWrite(sidecar))
                {
                    file.SetLength(5L << 30); // sparse
                }

                break;
        }
    }

    private static async Task<RecordedVault> CreateWithTwoLongNamesAsync()
    {
        RecordedVault vault = await RecordedVault.CreateAsync(TestVaultFormat.Uvf);
        foreach (string name in new[] { First, Second, "short" })
        {
            await vault.Manager.WriteAllBytesAsync("/" + name, Content);
        }

        return vault;
    }

    private static bool IsShortenedOrSidecar(string path) => NameShortening.IsSidecar(Path.GetFileName(path))
        || NameShortening.TryParseShortened(Path.GetFileName(path), out _, out _);

    /// <summary>The look-up of the file shows its stored name.</summary>
    private static async Task<string> SidecarOfAsync(RecordedVault vault, string name)
    {
        string? stored = null;
        vault.Recorder.BeforePath = (_, path) => stored ??= path.EndsWith(".shortened.uvf", StringComparison.Ordinal) ? path : null;
        await vault.Manager.FileExistsAsync("/" + name);
        vault.Recorder.BeforePath = null;
        string sidecar = Path.GetFileName(stored!).Replace(".shortened", ".original", StringComparison.Ordinal);
        return vault.PhysicalFiles().Single(path => Path.GetFileName(path) == sidecar);
    }

    private static async Task<string[]> NamesInNewVaultAsync(RecordedVault vault)
    {
        await using RecordedVault other = await vault.OpenAgainAsync();
        return (await other.Manager.ListDirectoryAsync("/")).Select(entry => entry.Filename).ToArray();
    }
}
