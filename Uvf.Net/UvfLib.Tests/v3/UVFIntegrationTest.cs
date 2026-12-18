using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using UvfLib.Core.V3;
using UvfLib.Core.Common;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.V3
{
    [TestClass]
    public class UVFIntegrationTest
    {
        private static RandomNumberGenerator CSPRNG;
        private static UVFMasterkey masterkey;
        private static ICryptor cryptor;

        [ClassInitialize]
        public static void SetUp(TestContext context)
        {
            CSPRNG = RandomNumberGenerator.Create();

            var seeds = new Dictionary<int, byte[]>
            {
                [SeedId.Parse("HDm38g")] = Base64Url.Decode("ypeBEsobvcr6wjGzmiPcTaeG7_gUfE5yuYB3ha_uSLs"),
                [SeedId.Parse("gBryKw")] = Base64Url.Decode("PiPoFgA5WUoziU9lZOGxNIu9egCI1CxKy3PurtWcAJ0"),
                [SeedId.Parse("QBsJFg")] = Base64Url.Decode("Ln0sA6lQeuJl7PW1NWiFpTOTogKdJBOUmXJloaJa78Y"),
            };
            byte[] salt = Base64Url.Decode("NIlr89R7FhochyP4yuXZmDqCnQ0dBB3UZ2D-6oiIjr8");
            masterkey = new UVFMasterkeyImpl(seeds, salt, SeedId.Parse("HDm38g"), SeedId.Parse("QBsJFg"));
            cryptor = CryptorProvider.ForScheme(CryptorProvider.Scheme.UVF_DRAFT).Provide(masterkey, CSPRNG);
        }

        [ClassCleanup]
        public static void TearDown()
        {
            CSPRNG.Dispose();
        }

        [TestMethod]
        [DisplayName("Root dir id must be deterministic")]
        public void TestRootDirId()
        {
            byte[] rootDirId = masterkey.GetRootDirId();
            Assert.AreEqual("5WEGzwKkAHPwVSjT2Brr3P3zLz7oMiNpMn/qBvht7eM=", Convert.ToBase64String(rootDirId));
        }

        [TestMethod]
        [DisplayName("Root dir hash must be deterministic")]
        public void TestRootDirHash()
        {
            byte[] rootDirId = Convert.FromBase64String("5WEGzwKkAHPwVSjT2Brr3P3zLz7oMiNpMn/qBvht7eM=");
            var fileNameCryptorImpl = (FileNameCryptorImpl)cryptor.FileNameCryptor(masterkey.GetFirstRevision());
            string dirHash = fileNameCryptorImpl.HashDirectoryId(rootDirId);
            Assert.AreEqual("RZK7ZH7KBXULNEKBMGX3CU42PGUIAIX4", dirHash);
        }

        [TestMethod]
        [DisplayName("Encrypt and Decrypt dir.uvf for root directory")]
        public void TestRootDirUvfEncryptionAndDecryption()
        {
            // --- Encryption Part ---
            var rootDirMetadata = cryptor.DirectoryContentCryptor().RootDirectoryMetadata();
            byte[] encryptedResult = cryptor.DirectoryContentCryptor().EncryptDirectoryMetadata(rootDirMetadata);

            // Check UVF signature and spec version
            byte[] magicBytes = new byte[4];
            Array.Copy(encryptedResult, magicBytes, 4);
            CollectionAssert.AreEqual(new byte[] { 0x75, 0x76, 0x66, 0x02 }, magicBytes, "Expected to begin with the UVF signature and spec version 2 (Encryption)");

            // Check seed 
            byte[] seedBytes = new byte[4];
            Array.Copy(encryptedResult, 4, seedBytes, 0, 4);
            byte[] expectedSeed = Enumerable.Reverse(BitConverter.GetBytes(SeedId.Parse("HDm38g"))).Take(4).ToArray();
            CollectionAssert.AreEqual(expectedSeed, seedBytes, "Expected seed to be the one from GetFirstRevision (HDm38g) (Encryption)");

            // --- Decryption Part ---
            // Cast rootDirMetadata to DirectoryMetadataImpl to access GetDirIdBytes for AAD
            DirectoryMetadataImpl rootDirMetadataImpl = DirectoryMetadataImpl.Cast(rootDirMetadata);
            Core.Api.DirectoryMetadata decryptedResult = cryptor.DirectoryContentCryptor().DecryptDirectoryMetadata(encryptedResult, rootDirMetadataImpl.GetDirIdBytes());

            Assert.IsInstanceOfType(decryptedResult, typeof(DirectoryMetadataImpl));
            DirectoryMetadataImpl metadata = (DirectoryMetadataImpl)decryptedResult;

            CollectionAssert.AreEqual(masterkey.GetRootDirId(), metadata.GetDirIdBytes(), "Decrypted DirId does not match masterkey's RootDirId."); // Use GetDirIdBytes for comparison
            Assert.AreEqual(masterkey.GetFirstRevision(), metadata.SeedId, "Decrypted SeedId does not match masterkey's FirstRevision."); // Use SeedId property
        }

        [TestMethod]
        [DisplayName("Encrypt file containing 'Hello, World!'")]
        public void TestContentEncryption()
        {
            byte[] cleartext = Encoding.UTF8.GetBytes("Hello, World!");
            byte[] result = EncryptFile(cleartext, cryptor);

            // Check UVF signature and spec version
            byte[] magicBytes = new byte[4];
            Array.Copy(result, magicBytes, 4);
            CollectionAssert.AreEqual(new byte[] { 0x75, 0x76, 0x66, 0x02 }, magicBytes, "Expected to begin with the UVF signature and spec version 2");

            // Check seed 
            byte[] seedBytes = new byte[4];
            Array.Copy(result, 4, seedBytes, 0, 4);
            // Expected seed should be the latest one
            int latestSeedId = SeedId.Parse("QBsJFg"); // named as the latest
            byte[] expectedSeed = Enumerable.Reverse(BitConverter.GetBytes(latestSeedId)).Take(4).ToArray(); // Big Endian bytes of the latest seed ID
            CollectionAssert.AreEqual(expectedSeed, seedBytes, "Expected seed to be latest seed (QBsJFg)");
        }

        [TestMethod]
        [DisplayName("Decrypt file containing 'Hello, World!'")]
        public void TestContentDecryption()
        {
            // Java vector; recomputed are the content tag for the 4-byte block number and the header tag for version byte 2
            byte[] input = Convert.FromBase64String("dXZmAkAbCRZxhI5sPsMiMlAQpwXzsOw13pBVX/yHydeHoOlHBS9d+wVpmRvzUKx5HQUmtGAug6ieVH7MUGDsZ1VuHg+Vc5dIADKnGUOwgF20kkc/EpGzrrgkS3C9CVdvX8BrevzVKrptlLCe9w==");
            byte[] result = DecryptFile(input, cryptor);

            Assert.AreEqual(13, result.Length);
            Assert.AreEqual("Hello, World!", Encoding.UTF8.GetString(result));
        }

        [TestMethod]
        [DisplayName("Create reference directory structure")]
        public void TestCreateReferenceDirStructure()
        {
            string tempPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Directory.CreateDirectory(tempPath);

            try
            {
                var dirContentCryptor = cryptor.DirectoryContentCryptor();

                // ROOT
                var rootDirMetadata = cryptor.DirectoryContentCryptor().RootDirectoryMetadata();
                string rootDirPath = dirContentCryptor.DirPath(rootDirMetadata);
                string rootDirUvfFilePath = Path.Combine(rootDirPath, "dir.uvf");
                byte[] rootDirUvfFileContents = dirContentCryptor.EncryptDirectoryMetadata(rootDirMetadata);

                Directory.CreateDirectory(Path.Combine(tempPath, rootDirPath));
                File.WriteAllBytes(Path.Combine(tempPath, rootDirUvfFilePath), rootDirUvfFileContents);
                var filesWithinRootDir = dirContentCryptor.FileNameEncryptor(rootDirMetadata);

                // ROOT/foo.txt
                string fooFileName = filesWithinRootDir.Encrypt("foo.txt");
                string fooFilePath = Path.Combine(rootDirPath, fooFileName);
                byte[] fooFileContents = EncryptFile(Encoding.UTF8.GetBytes("Hello Foo"), cryptor);
                File.WriteAllBytes(Path.Combine(tempPath, fooFilePath), fooFileContents);

                // ROOT/subdir
                var subDirMetadata = dirContentCryptor.NewDirectoryMetadata();
                string subDirName = filesWithinRootDir.Encrypt("subdir");
                string subDirUvfFilePath1 = Path.Combine(rootDirPath, subDirName, "dir.uvf");
                byte[] subDirUvfFileContents1 = dirContentCryptor.EncryptDirectoryMetadata(subDirMetadata);

                Directory.CreateDirectory(Path.Combine(tempPath, rootDirPath, subDirName));
                File.WriteAllBytes(Path.Combine(tempPath, subDirUvfFilePath1), subDirUvfFileContents1);

                string subDirPath = dirContentCryptor.DirPath(subDirMetadata);
                string subDirUvfFilePath2 = Path.Combine(subDirPath, "dir.uvf");
                byte[] subDirUvfFileContents2 = dirContentCryptor.EncryptDirectoryMetadata(subDirMetadata);

                Directory.CreateDirectory(Path.Combine(tempPath, subDirPath));
                File.WriteAllBytes(Path.Combine(tempPath, subDirUvfFilePath2), subDirUvfFileContents2);
                var filesWithinSubDir = dirContentCryptor.FileNameEncryptor(subDirMetadata);

                // ROOT/subdir/bar.txt
                string barFileName = filesWithinSubDir.Encrypt("bar.txt");
                string barFilePath = Path.Combine(subDirPath, barFileName);
                byte[] barFileContents = EncryptFile(Encoding.UTF8.GetBytes("Hello Bar"), cryptor);
                File.WriteAllBytes(Path.Combine(tempPath, barFilePath), barFileContents);

                // Verify directory structure was created
                Assert.IsTrue(Directory.Exists(Path.Combine(tempPath, rootDirPath)));
                Assert.IsTrue(File.Exists(Path.Combine(tempPath, rootDirUvfFilePath)));
                Assert.IsTrue(File.Exists(Path.Combine(tempPath, fooFilePath)));
                Assert.IsTrue(Directory.Exists(Path.Combine(tempPath, rootDirPath, subDirName)));
                Assert.IsTrue(File.Exists(Path.Combine(tempPath, subDirUvfFilePath1)));
                Assert.IsTrue(Directory.Exists(Path.Combine(tempPath, subDirPath)));
                Assert.IsTrue(File.Exists(Path.Combine(tempPath, subDirUvfFilePath2)));
                Assert.IsTrue(File.Exists(Path.Combine(tempPath, barFilePath)));
            }
            finally
            {
                // Clean up
                try
                {
                    Directory.Delete(tempPath, true);
                }
                catch
                {
                    // Ignore cleanup errors
                }
            }
        }

        private static byte[] EncryptFile(byte[] cleartext, ICryptor cryptor)
            => UvfSmallFile.Encrypt(UvfNodeType.File, (CryptorImpl)cryptor, cleartext);

        private static byte[] DecryptFile(byte[] ciphertext, ICryptor cryptor)
            => UvfSmallFile.Decrypt(UvfNodeType.File, (CryptorImpl)cryptor, ciphertext, out _);
    }
}
