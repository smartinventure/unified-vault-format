using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Master;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.Uvf;

/// <summary>Opens the vault of the UVF specification like an application does.</summary>
[TestClass]
public class VectorVaultTests
{
    private const string Password = "password";
    private static readonly SpecVectors s_vectors = SpecVectors.Load(1);

    [TestMethod]
    public Task VectorVault_V1_ReadsEveryObject() => ReadEveryObjectAsync(s_vectors);

    /// <summary>With a file, a directory and a symlink whose names are shortened.</summary>
    [TestMethod]
    public async Task VectorVault_V2_ReadsEveryObject()
    {
        SpecVectors vectors = SpecVectors.Load(2);
        string[] longNames = vectors.Names.Where(name => name.CiphertextName.Length > 100).Select(name => name.CleartextName).ToArray();
        Assert.AreEqual(3, longNames.Length);

        List<string> found = await ReadEveryObjectAsync(vectors);

        CollectionAssert.IsSubsetOf(longNames, found.Select(path => Path.GetFileName(path)).ToArray());
    }

    private static async Task<List<string>> ReadEveryObjectAsync(SpecVectors vectors)
    {
        using var directory = new TempDirectory();
        directory.CopyFrom(Path.Combine(vectors.Directory, "vault"));
        string[] before = directory.Files();
        using VaultManager vault = await VaultManager.LoadUvfVaultAsync(directory.Path, Password.ToCharArray());

        var found = new List<string>();
        await ReadTreeAsync(vectors, vault, "/", found);

        // Directories are listed twice, as each dir.uvf has two copies.
        string[] expected = vectors.Objects.Select(item => item.CleartextPath).Where(path => path != "/").Distinct().ToArray();
        CollectionAssert.AreEquivalent(expected, found);
        CollectionAssert.Contains(found, "/Rotated/File.txt");
        CollectionAssert.Contains(found, "/Symlink");
        CollectionAssert.AreEquivalent(before, directory.Files());
        return found;
    }

    [TestMethod]
    public async Task VectorVault_V1_NewFilesHaveItsVersionAndLatestSeed()
    {
        using var directory = new TempDirectory();
        directory.CopyFrom(Path.Combine(s_vectors.Directory, "vault"));
        string[] before = directory.Files();
        using (VaultManager vault = await VaultManager.LoadUvfVaultAsync(directory.Path, Password.ToCharArray()))
        {
            await vault.WriteAllTextAsync("/New.txt", "new");
            Assert.AreEqual("new", await vault.ReadAllTextAsync("/New.txt"));
        }

        byte[] header = File.ReadAllBytes(directory.Files().Except(before).Single())[..8];

        Assert.AreEqual("uvf\u0001", Encoding.ASCII.GetString(header, 0, 4));
        CollectionAssert.AreEqual(s_vectors.Seeds[^1].SeedDigest[..4], header[4..]);
    }

    [TestMethod]
    public async Task VectorVault_V1_SeedDigestsAreThoseOfTheVectors()
    {
        using var directory = new TempDirectory();
        directory.CopyFrom(Path.Combine(s_vectors.Directory, "vault"));
        using VaultManager vault = await VaultManager.LoadUvfVaultAsync(directory.Path, Password.ToCharArray());

        CollectionAssert.AreEquivalent(
            s_vectors.Seeds.Select(seed => Convert.ToHexString(seed.SeedDigest)).ToArray(),
            vault.SeedDigests.Select(Convert.ToHexString).ToArray());
    }

    private static async Task ReadTreeAsync(SpecVectors vectors, VaultManager vault, string directory, List<string> found)
    {
        foreach (var entry in await vault.ListDirectoryAsync(directory))
        {
            string path = entry.VirtualPath;
            found.Add(path);
            if (entry.IsDirectory)
            {
                await ReadTreeAsync(vectors, vault, path, found);
                continue;
            }

            var storage = (UvfStorageDecorator)vault.EncryptingStorage;
            byte[] content = await storage.IsSymlinkAsync(path)
                ? Encoding.UTF8.GetBytes(await storage.ReadSymlinkAsync(path))
                : await vault.ReadAllBytesAsync(path);
            CollectionAssert.AreEqual(
                vectors.Objects.Single(item => item.CleartextPath == path).CleartextSha256, SHA256.HashData(content), path);
        }
    }
}
