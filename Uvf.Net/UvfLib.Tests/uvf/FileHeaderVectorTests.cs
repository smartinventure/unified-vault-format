using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;

namespace UvfLib.Tests.Uvf;

/// <summary>The file headers of the upstream vectors, and what makes a header invalid.</summary>
[TestClass]
public class FileHeaderVectorTests
{
    private const int VersionPosition = 3;
    private const int SeedIdPosition = 4;

    private static readonly RandomNumberGenerator s_random = RandomNumberGenerator.Create();

    [TestMethod]
    [DataRow(1, 13)]
    [DataRow(2, 17)]
    public void Encrypt_EveryVectorObject_ReproducesTheHeader(int version, int objectCount)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using UVFMasterkeyImpl masterkey = vectors.CreateMasterkey();
        Assert.AreEqual(objectCount, vectors.Objects.Count);

        foreach (SpecObject entry in vectors.Objects)
        {
            FileHeaderCryptorImpl cryptor = CreateCryptor(masterkey, version, NodeTypeOf(entry));
            using var header = new FileHeaderImpl(
                entry.SeedId, entry.HeaderNonce, new DestroyableSecretKey(entry.FileContentKey, "AES"));

            CollectionAssert.AreEqual(entry.Header, cryptor.EncryptHeader(header).ToArray(), entry.CleartextPath);
            CollectionAssert.AreEqual(entry.Header, entry.Ciphertext[..FileHeaderImpl.SIZE], entry.CleartextPath);
        }
    }

    /// <summary>Headers of both spec versions are read, whatever the version of the vault is.</summary>
    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(1, 2)]
    [DataRow(2, 1)]
    [DataRow(2, 2)]
    public void Decrypt_EveryVectorObject_YieldsNonceKeyAndSeed(int version, int vaultVersion)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using UVFMasterkeyImpl masterkey = vectors.CreateMasterkey();

        foreach (SpecObject entry in vectors.Objects)
        {
            FileHeaderCryptorImpl cryptor = CreateCryptor(masterkey, vaultVersion, NodeTypeOf(entry));
            using FileHeaderImpl header = FileHeaderImpl.Cast(cryptor.DecryptHeader(entry.Header));

            Assert.AreEqual(entry.SeedId, header.GetSeedId(), entry.CleartextPath);
            CollectionAssert.AreEqual(entry.HeaderNonce, header.GetNonce(), entry.CleartextPath);
            CollectionAssert.AreEqual(entry.FileContentKey, header.GetContentKey().GetEncoded(), entry.CleartextPath);
        }
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void Create_NewHeader_CarriesVersionAndSeedOfTheCryptor(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using UVFMasterkeyImpl masterkey = vectors.CreateMasterkey();
        FileHeaderCryptorImpl cryptor = CreateCryptor(masterkey, version, UvfNodeType.File);

        using FileHeader header = cryptor.Create();
        byte[] encrypted = cryptor.EncryptHeader(header).ToArray();

        CollectionAssert.AreEqual(new[] { (byte)'u', (byte)'v', (byte)'f', (byte)version }, encrypted[..SeedIdPosition]);
        Assert.AreEqual(SeedId.ToText(masterkey.GetCurrentRevision()), vectors.Seeds[^1].SeedIdBase64Url);
        CollectionAssert.AreEqual(vectors.Seeds[^1].SeedDigest[..4], encrypted[SeedIdPosition..8]);
    }

    [TestMethod]
    public void Decrypt_DirectoryHeaderAsFile_Throws()
        => AssertOnlyReadableAs(UvfNodeType.Directory);

    [TestMethod]
    public void Decrypt_FileHeaderAsOtherNodeType_Throws()
        => AssertOnlyReadableAs(UvfNodeType.File);

    [TestMethod]
    public void Decrypt_SymlinkHeaderAsOtherNodeType_Throws()
        => AssertOnlyReadableAs(UvfNodeType.Symlink);

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    [DataRow(255)]
    public void Decrypt_UnsupportedVersionByte_Throws(int versionByte)
    {
        byte[] header = VectorHeader(UvfNodeType.File);
        header[VersionPosition] = (byte)versionByte;

        AssertRejected<InvalidCiphertextException>(header);
    }

    [TestMethod]
    public void Decrypt_VersionByteChanged_FailsAuthentication()
    {
        byte[] header = VectorHeader(UvfNodeType.File);
        Assert.AreEqual(2, header[VersionPosition]);
        header[VersionPosition] = 1;

        AssertRejected<AuthenticationFailedException>(header);
    }

    [TestMethod]
    public void Decrypt_UnknownSeedId_Throws()
    {
        byte[] header = VectorHeader(UvfNodeType.File);
        header[SeedIdPosition] ^= 1;

        AssertRejected<InvalidCiphertextException>(header);
    }

    [TestMethod]
    public void Decrypt_OtherMagicBytes_Throws()
    {
        byte[] header = VectorHeader(UvfNodeType.File);
        header[2] = (byte)'x';

        AssertRejected<InvalidCiphertextException>(header);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    public void Constructor_UnsupportedVersion_Throws(int version)
    {
        using UVFMasterkeyImpl masterkey = SpecVectors.Load(2).CreateMasterkey();

        Assert.ThrowsException<ArgumentOutOfRangeException>(() => CreateCryptor(masterkey, version, UvfNodeType.File));
    }

    private static void AssertOnlyReadableAs(UvfNodeType nodeType)
    {
        using UVFMasterkeyImpl masterkey = SpecVectors.Load(2).CreateMasterkey();
        byte[] header = VectorHeader(nodeType);

        CreateCryptor(masterkey, 2, nodeType).DecryptHeader(header).Dispose();
        foreach (UvfNodeType other in Enum.GetValues<UvfNodeType>().Where(type => type != nodeType))
        {
            Assert.ThrowsException<AuthenticationFailedException>(
                () => CreateCryptor(masterkey, 2, other).DecryptHeader(header), other.ToString());
        }
    }

    private static void AssertRejected<TException>(byte[] header)
        where TException : Exception
    {
        using UVFMasterkeyImpl masterkey = SpecVectors.Load(2).CreateMasterkey();
        FileHeaderCryptorImpl cryptor = CreateCryptor(masterkey, 2, UvfNodeType.File);

        Assert.ThrowsException<TException>(() => cryptor.DecryptHeader(header));
    }

    private static FileHeaderCryptorImpl CreateCryptor(UVFMasterkeyImpl masterkey, int version, UvfNodeType nodeType)
        => new(masterkey, s_random, masterkey.GetCurrentRevision(), version, nodeType);

    private static byte[] VectorHeader(UvfNodeType nodeType)
        => SpecVectors.Load(2).Objects.First(entry => NodeTypeOf(entry) == nodeType).Header;

    private static UvfNodeType NodeTypeOf(SpecObject entry) => entry.HeaderContext switch
    {
        "fileHeader" => UvfNodeType.File,
        "dirHeader" => UvfNodeType.Directory,
        "symlinkHeader" => UvfNodeType.Symlink,
        _ => throw new InvalidDataException($"Unknown context {entry.HeaderContext}."),
    };
}
