using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;

namespace UvfLib.Tests.Common;

[TestClass]
public class EcdhKeyMaterialTests
{
    private const int HeaderLength = 5;
    private const int SaltLength = 16;
    private const int NonceLength = 12;
    private const int TagLength = 16;

    private static readonly char[] Password = "key password".ToCharArray();

    [TestMethod]
    public void ExportEncryptedPrivateKey_AnyKey_Uses600000Iterations()
    {
        using ECDiffieHellman key = EcdhKeyMaterial.GenerateKeyPair();
        byte[] blob = EcdhKeyMaterial.ExportEncryptedPrivateKey(key, Password);

        ReadOnlySpan<byte> rest = blob.AsSpan(HeaderLength);
        byte[] wrappingKey = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(Password), rest[..SaltLength], 600_000, HashAlgorithmName.SHA256, 32);
        rest = rest[SaltLength..];
        byte[] pkcs8 = new byte[rest.Length - NonceLength - TagLength];
        using var gcm = new AesGcm(wrappingKey, TagLength);
        gcm.Decrypt(rest[..NonceLength], rest[(NonceLength + TagLength)..], rest.Slice(NonceLength, TagLength), pkcs8);

        CollectionAssert.AreEqual(key.ExportPkcs8PrivateKey(), pkcs8);
    }

    [TestMethod]
    public void ImportEncryptedPrivateKey_ExportedKey_GivesSameKey()
    {
        using ECDiffieHellman key = EcdhKeyMaterial.GenerateKeyPair();
        using ECDiffieHellman imported = EcdhKeyMaterial.ImportEncryptedPrivateKey(
            EcdhKeyMaterial.ExportEncryptedPrivateKey(key, Password), Password);

        CollectionAssert.AreEqual(key.ExportSubjectPublicKeyInfo(), imported.ExportSubjectPublicKeyInfo());
    }

    [TestMethod]
    public void ImportEncryptedPrivateKey_PlatformPkcs8_Throws()
    {
        using ECDiffieHellman key = EcdhKeyMaterial.GenerateKeyPair();
        byte[] blob = key.ExportEncryptedPkcs8PrivateKey(
            Password, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));

        Assert.ThrowsException<CryptographicException>(() => EcdhKeyMaterial.ImportEncryptedPrivateKey(blob, Password));
    }

    [TestMethod]
    public void ImportEncryptedPrivateKey_OlderVersionOrTruncated_Throws()
    {
        using ECDiffieHellman key = EcdhKeyMaterial.GenerateKeyPair();
        byte[] blob = EcdhKeyMaterial.ExportEncryptedPrivateKey(key, Password);
        byte[] older = (byte[])blob.Clone();
        older[HeaderLength - 1] = 1;

        Assert.ThrowsException<CryptographicException>(() => EcdhKeyMaterial.ImportEncryptedPrivateKey(older, Password));
        Assert.ThrowsException<CryptographicException>(() => EcdhKeyMaterial.ImportEncryptedPrivateKey(blob[..20], Password));
        Assert.ThrowsException<CryptographicException>(() => EcdhKeyMaterial.ImportEncryptedPrivateKey(Array.Empty<byte>(), Password));
    }
}
