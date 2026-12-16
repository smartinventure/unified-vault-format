using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;
using UvfLib.Vault.VaultHelpers;

namespace UvfLib.Tests.Uvf;

/// <summary>The file body of the upstream vector files, block by block with the listed content key and nonces.</summary>
[TestClass]
public class FileContentVectorTests
{
    private const int HeaderSize = 68;

    public static IEnumerable<object[]> Files =>
        from version in new[] { 1, 2 }
        from path in new[] { "/Subdirectory/0.bin", "/Subdirectory/32740.bin", "/Subdirectory/32741.bin", "/File.txt" }
        select new object[] { version, path };

    [TestMethod]
    [DynamicData(nameof(Files))]
    public void Encrypt_ListedNonces_ProducesTheVectorFile(int version, string path)
    {
        SpecObject file = LoadFile(version, path);
        using FileHeaderImpl header = CreateHeader(file);
        using ChunkCipher cipher = ChunkCipher.For(header);
        Assert.AreSame(BlockLayout.Uvf, cipher.Layout);
        var body = new MemoryStream();

        int offset = 0;
        foreach (SpecBlock block in file.Blocks)
        {
            byte[] encrypted = new byte[block.CleartextLength + ChunkCipher.Overhead];
            int written = cipher.Encrypt(
                file.Cleartext.AsSpan(offset, block.CleartextLength), encrypted, block.Index, block.Nonce);

            Assert.AreEqual(encrypted.Length, written);
            CollectionAssert.AreEqual(block.CiphertextSha256, SHA256.HashData(encrypted.AsSpan(12, block.CleartextLength)));
            CollectionAssert.AreEqual(block.Tag, encrypted[^16..]);
            body.Write(encrypted);
            offset += block.CleartextLength;
        }

        CollectionAssert.AreEqual(file.Ciphertext[HeaderSize..], body.ToArray());
        Assert.AreEqual(file.Ciphertext.Length, BlockLayout.Uvf.CiphertextLength(file.Cleartext.Length));
    }

    [TestMethod]
    [DynamicData(nameof(Files))]
    public void Decrypt_VectorFile_ProducesTheCleartext(int version, string path)
    {
        SpecObject file = LoadFile(version, path);
        using FileHeaderImpl header = CreateHeader(file);
        using ChunkCipher cipher = ChunkCipher.For(header);
        var cleartext = new MemoryStream();
        byte[] buffer = new byte[BlockLayout.Uvf.CleartextSize];

        for (int start = HeaderSize, index = 0; start < file.Ciphertext.Length; start += BlockLayout.Uvf.CiphertextSize, index++)
        {
            int size = Math.Min(BlockLayout.Uvf.CiphertextSize, file.Ciphertext.Length - start);
            cleartext.Write(buffer, 0, cipher.Decrypt(file.Ciphertext.AsSpan(start, size), buffer, index));
        }

        Assert.AreEqual(BlockLayout.Uvf.CleartextLength(file.Ciphertext.Length), cleartext.Length);
        CollectionAssert.AreEqual(file.CleartextSha256, SHA256.HashData(cleartext.ToArray()));
    }

    /// <summary>dir.uvf goes through the content cryptor instead of the stream ciphers; both must agree.</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void DecryptChunk_EveryVectorObject_AgreesWithTheStreamCipher(int version)
    {
        SpecVectors vectors = SpecVectors.Load(version);
        using var random = RandomNumberGenerator.Create();
        using var masterkey = new UVFMasterkeyImpl(new Dictionary<int, byte[]> { [1] = new byte[32] }, new byte[32], 1, 1);
        var cryptor = new FileContentCryptorImpl(masterkey, random);

        foreach (SpecObject file in vectors.Objects)
        {
            using FileHeaderImpl header = CreateHeader(file);
            var cleartext = new MemoryStream();
            for (int start = HeaderSize, index = 0; start < file.Ciphertext.Length; start += cryptor.CiphertextChunkSize(), index++)
            {
                int size = Math.Min(cryptor.CiphertextChunkSize(), file.Ciphertext.Length - start);
                cleartext.Write(cryptor.DecryptChunk(file.Ciphertext.AsMemory(start, size), index, header, true).Span);
            }

            CollectionAssert.AreEqual(file.Cleartext, cleartext.ToArray(), file.CleartextPath);
        }
    }

    private static SpecObject LoadFile(int version, string path)
        => SpecVectors.Load(version).Objects.Single(entry => entry.CleartextPath == path);

    private static FileHeaderImpl CreateHeader(SpecObject file)
        => new(0, file.HeaderNonce, new DestroyableSecretKey((byte[])file.FileContentKey.Clone(), "AES"));
}
