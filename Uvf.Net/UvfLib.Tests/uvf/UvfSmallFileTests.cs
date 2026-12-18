using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;

namespace UvfLib.Tests.Uvf;

/// <summary>dir.uvf and symlink.uvf: one format, a header key of their own each.</summary>
[TestClass]
public class UvfSmallFileTests
{
    private const int HeaderSize = UvfStreamFixture.HeaderSize;
    private const int Block = UvfStreamFixture.Block;
    private const int BlockOnDisk = UvfStreamFixture.BlockOnDisk;

    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void CreateVault(TestContext _) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void DeleteVault() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(1, 5)]
    [DataRow(2, 7)]
    public void DecryptDirectory_EveryVectorDirectory_YieldsIdAndSeed(int version, int count)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using CryptorImpl cryptor = CreateCryptor(vectors);
        SpecObject[] directories = vectors.Objects.Where(entry => entry.HeaderContext == "dirHeader").ToArray();
        Assert.AreEqual(count, directories.Length);

        foreach (SpecObject entry in directories)
        {
            DirectoryMetadataImpl metadata = DirectoryMetadataImpl.Cast(
                cryptor.DirectoryContentCryptor().DecryptDirectoryMetadata(entry.Ciphertext));

            CollectionAssert.AreEqual(entry.Cleartext, metadata.GetDirIdBytes(), entry.CleartextPath);
            Assert.AreEqual(entry.SeedId, metadata.SeedId, entry.CleartextPath);
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Decrypt_EveryVectorSymlink_YieldsTheTarget(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using CryptorImpl cryptor = CreateCryptor(vectors);
        SpecObject[] symlinks = vectors.Objects.Where(entry => entry.HeaderContext == "symlinkHeader").ToArray();
        Assert.AreEqual(version, symlinks.Length);

        foreach (SpecObject entry in symlinks)
        {
            byte[] target = UvfSmallFile.Decrypt(UvfNodeType.Symlink, cryptor, entry.Ciphertext, out int seedId);

            CollectionAssert.AreEqual(entry.Cleartext, target, entry.CleartextPath);
            Assert.AreEqual(entry.SeedId, seedId);
        }
    }

    [TestMethod]
    public void EncryptDirectory_OlderSeed_KeepsItsSeedInBothCopies()
    {
        SpecVectors vectors = SpecVectors.Load(2);
        using CryptorImpl cryptor = CreateCryptor(vectors);
        DirectoryContentCryptor directories = cryptor.DirectoryContentCryptor();
        DirectoryMetadata root = directories.RootDirectoryMetadata();

        byte[] first = directories.EncryptDirectoryMetadata(root);
        byte[] second = directories.EncryptDirectoryMetadata(root);

        Assert.AreEqual(128, first.Length);
        CollectionAssert.AreEqual(vectors.Objects[0].Header[..8], first[..8]);
        CollectionAssert.AreEqual(first[..8], second[..8]);
        CollectionAssert.AreNotEqual(first[8..HeaderSize], second[8..HeaderSize]);
        Assert.AreEqual(root.DirId, directories.DecryptDirectoryMetadata(second).DirId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(31)]
    [DataRow(33)]
    [DataRow(Block)]
    public void DecryptDirectory_Not32Bytes_Throws(int length)
    {
        using CryptorImpl cryptor = CreateCryptor(SpecVectors.Load(2));
        byte[] file = UvfSmallFile.Encrypt(UvfNodeType.Directory, cryptor, new byte[length]);

        Assert.ThrowsException<InvalidCiphertextException>(
            () => cryptor.DirectoryContentCryptor().DecryptDirectoryMetadata(file));
    }

    [TestMethod]
    public void DecryptDirectory_OtherNodeTypes_Throws()
    {
        using CryptorImpl cryptor = CreateCryptor(SpecVectors.Load(2));
        foreach (UvfNodeType nodeType in new[] { UvfNodeType.File, UvfNodeType.Symlink })
        {
            byte[] file = UvfSmallFile.Encrypt(nodeType, cryptor, new byte[32]);

            Assert.ThrowsException<AuthenticationFailedException>(
                () => cryptor.DirectoryContentCryptor().DecryptDirectoryMetadata(file), nodeType.ToString());
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(Block - 1)]
    [DataRow(Block)]
    [DataRow(Block + 1)]
    [DataRow(2 * Block)]
    public void Encrypt_AnyLength_RoundTripsWithTheBodyOfAnyFile(int length)
    {
        using CryptorImpl cryptor = CreateCryptor(SpecVectors.Load(2));
        byte[] cleartext = UvfStreamFixture.Data(length);

        byte[] file = UvfSmallFile.Encrypt(UvfNodeType.Symlink, cryptor, cleartext);

        Assert.AreEqual(BlockLayout.Uvf.CiphertextLength(length), file.Length);
        CollectionAssert.AreEqual(cleartext, UvfSmallFile.Decrypt(UvfNodeType.Symlink, cryptor, file, out _));
    }

    [TestMethod]
    public void Decrypt_CutOrChangedFile_Throws()
    {
        using CryptorImpl cryptor = CreateCryptor(SpecVectors.Load(2));
        byte[] file = UvfSmallFile.Encrypt(UvfNodeType.Symlink, cryptor, new byte[2 * Block]);
        byte[] changed = (byte[])file.Clone();
        changed[^1] ^= 1;

        foreach (int size in new[] { 0, HeaderSize - 1, HeaderSize, HeaderSize + 27, HeaderSize + BlockOnDisk })
        {
            Assert.ThrowsException<InvalidCiphertextException>(() => Decrypt(file[..size]), size.ToString());
        }

        Assert.ThrowsException<AuthenticationFailedException>(() => Decrypt(file[..(HeaderSize + BlockOnDisk + 100)]));
        Assert.ThrowsException<AuthenticationFailedException>(() => Decrypt(changed));

        byte[] Decrypt(byte[] bytes) => UvfSmallFile.Decrypt(UvfNodeType.Symlink, cryptor, bytes, out _);
    }

    [TestMethod]
    public void Vault_NodePresentedAsAnotherType_Throws()
    {
        byte[] content = UvfStreamFixture.Data(32);
        byte[] file = s_fixture.Encrypt(content);
        byte[] symlink = s_fixture.Vault.EncryptSymlinkTarget(new string('x', 32));
        byte[] directory = s_fixture.Vault.EncryptDirectoryMetadata(s_fixture.Vault.CreateNewDirectoryMetadata());

        foreach (byte[] other in new[] { file, symlink })
        {
            Assert.ThrowsException<AuthenticationFailedException>(() => s_fixture.Vault.DecryptDirectoryMetadata(other));
        }

        foreach (byte[] other in new[] { file, directory })
        {
            Assert.ThrowsException<AuthenticationFailedException>(() => s_fixture.Vault.DecryptSymlinkTarget(other));
        }

        foreach (byte[] other in new[] { symlink, directory })
        {
            Assert.ThrowsException<AuthenticationFailedException>(() => s_fixture.Decrypt(other));
        }
    }

    [TestMethod]
    public void Vault_EveryNodeType_WritesTheDefaultVersion()
    {
        byte[] expected = Encoding.ASCII.GetBytes("uvf").Append((byte)UvfSpec.DefaultVersion).ToArray();

        CollectionAssert.AreEqual(expected, s_fixture.Encrypt(new byte[1])[..4]);
        CollectionAssert.AreEqual(expected, s_fixture.Encrypt(new byte[1], randomWrite: true)[..4]);
        CollectionAssert.AreEqual(expected, s_fixture.Vault.EncryptSymlinkTarget("x")[..4]);
        CollectionAssert.AreEqual(
            expected, s_fixture.Vault.EncryptDirectoryMetadata(s_fixture.Vault.CreateNewDirectoryMetadata())[..4]);
    }

    /// <summary>Opening a file retries while it changes; a header that stays invalid fails with its own error.</summary>
    [TestMethod]
    [DataRow(3, 0)]
    [DataRow(3, 3)]
    [DataRow(4, 0xEE)]
    public void Vault_FileWithUnsupportedVersionOrUnknownSeed_Throws(int position, int value)
    {
        byte[] file = s_fixture.Encrypt(new byte[100]);
        // The fixture's seed ID is random and may begin with this value.
        file[position] = file[position] == value ? (byte)(value ^ 1) : (byte)value;

        Assert.ThrowsException<InvalidCiphertextException>(() => s_fixture.Decrypt(file));
        var stored = new MemoryStream();
        stored.Write(file);
        Assert.ThrowsException<InvalidCiphertextException>(() => s_fixture.OpenWriter(stored, randomWrite: true));
        CollectionAssert.AreEqual(file, stored.ToArray());
    }

    private static CryptorImpl CreateCryptor(SpecVectors vectors)
        => new(vectors.CreateMasterkey(), RandomNumberGenerator.Create());
}
