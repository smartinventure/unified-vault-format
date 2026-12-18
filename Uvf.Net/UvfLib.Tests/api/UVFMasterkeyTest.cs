using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using UvfLib.Core.Jwe;
using UvfLib.Core.V3;
using UvfLib.Core.Common;
using UvfLib.Core.Api;

namespace UvfLib.Tests.Api
{
    [TestClass]
    public class UVFMasterkeyTest
    {
        // Common test strings in Base64URL format (already properly formatted for testing)
        private static readonly string INITIAL_SEED_B64 = "HDm38g";  // Special 6-char ID
        private static readonly string LATEST_SEED_B64 = "QBsJFg";   // Special 6-char ID
        private static readonly string KDF_SALT_B64 = "NIlr89R7FhochyP4yuXZmDqCnQ0dBB3UZ2D-6oiIjr8";
        private static readonly string SEED_VALUE1_B64 = "ypeBEsobvcr6wjGzmiPcTaeG7_gUfE5yuYB3ha_uSLs";
        private static readonly string SEED_VALUE2_B64 = "Ln0sA6lQeuJl7PW1NWiFpTOTogKdJBOUmXJloaJa78Y";
        private static readonly string TEST_SEED_VALUE_B64 = "fP4V4oAjsUw5DqackAvLzA0oP1kAQZ0f5YFZQviXSuU";
        private static readonly string TEST_KDF_SALT_B64 = "HE4OP-2vyfLLURicF1XmdIIsWv0Zs6MobLKROUIEhQY";
        private static readonly string SUBKEY_RESULT_B64 = "PwnW2t/pK9dmzc+GTLdBSaB8ilcwsTq4sYOeiyo3cpU=";
        private static readonly string ROOT_DIR_ID_B64 = "24UBEDeGu5taq7U4GqyA0MXUXb9HTYS6p3t9vvHGJAc=";

        [TestMethod]
        [DisplayName("Test Base64 Conversion")]
        public void TestBase64Conversion()
        {
            // Test Base64Url.Decode (ensure it's accessible, might need to use Jose.Base64Url if UvfLib.Core.Common.Base64Url is different)
            byte[] decodedBytes = Base64Url.Decode(KDF_SALT_B64);
            Assert.IsNotNull(decodedBytes);
            Assert.AreEqual(32, decodedBytes.Length);

            // Test other samples
            Base64Url.Decode(SEED_VALUE1_B64);
            Base64Url.Decode(SEED_VALUE2_B64);
            Base64Url.Decode(TEST_SEED_VALUE_B64);
            Base64Url.Decode(TEST_KDF_SALT_B64);
        }

        [TestMethod]
        public void Constructor_Payload_TakesOverSeedsAndSalt()
        {
            var payload = new UvfPayload { InitialSeed = INITIAL_SEED_B64, LatestSeed = LATEST_SEED_B64, KdfSalt = KDF_SALT_B64 };
            payload.Seeds[INITIAL_SEED_B64] = Base64Url.Decode(SEED_VALUE1_B64);
            payload.Seeds[LATEST_SEED_B64] = Base64Url.Decode(SEED_VALUE2_B64);

            using var masterkey = new UVFMasterkeyImpl(payload, specVersion: 1);

            Assert.AreEqual(1, masterkey.SpecVersion);
            Assert.AreEqual(473544690, masterkey.InitialSeed);
            Assert.AreEqual(1075513622, masterkey.LatestSeed);
            CollectionAssert.AreEqual(DeriveExpected(SEED_VALUE1_B64, "rootDirId"), masterkey.GetRootDirId());
            using DestroyableSecretKey subkey = masterkey.SubKey(masterkey.LatestSeed, 32, Encoding.ASCII.GetBytes("fileHeader"), "AES");
            CollectionAssert.AreEqual(DeriveExpected(SEED_VALUE2_B64, "fileHeader"), subkey.GetEncoded());
        }

        [TestMethod]
        public void Constructor_Payload_KeepsOwnCopyOfSeeds()
        {
            var payload = new UvfPayload { InitialSeed = INITIAL_SEED_B64, LatestSeed = LATEST_SEED_B64, KdfSalt = KDF_SALT_B64 };
            payload.Seeds[INITIAL_SEED_B64] = Base64Url.Decode(SEED_VALUE1_B64);
            payload.Seeds[LATEST_SEED_B64] = Base64Url.Decode(SEED_VALUE2_B64);

            using var masterkey = new UVFMasterkeyImpl(payload, specVersion: 1);
            payload.Dispose();

            CollectionAssert.AreEqual(DeriveExpected(SEED_VALUE1_B64, "rootDirId"), masterkey.GetRootDirId());
        }

        [TestMethod]
        [DataRow("siv", 32)]
        [DataRow("fileHeader", 64)]
        [DataRow("unknown", 32)]
        public void SubKey_LengthNotThatOfContext_Throws(string context, int size)
        {
            using var masterkey = new UVFMasterkeyImpl(
                new Dictionary<int, byte[]> { { -1540072521, Base64Url.Decode(TEST_SEED_VALUE_B64) } },
                Base64Url.Decode(TEST_KDF_SALT_B64), -1540072521, -1540072521);

            Assert.ThrowsException<ArgumentException>(
                () => masterkey.SubKey(-1540072521, size, Encoding.ASCII.GetBytes(context), "AES"));
        }

        [TestMethod]
        [DisplayName("Test Subkey")]
        public void TestSubkey()
        {
            Dictionary<int, byte[]> seeds = new Dictionary<int, byte[]> {
                { -1540072521, Base64Url.Decode(TEST_SEED_VALUE_B64) }
            };
            byte[] kdfSalt = Base64Url.Decode(TEST_KDF_SALT_B64);

            using (var masterkeyImpl = new UVFMasterkeyImpl(seeds, kdfSalt, -1540072521, -1540072521))
            {
                using (DestroyableSecretKey subkey = masterkeyImpl.SubKey(-1540072521, 32, Encoding.ASCII.GetBytes("fileHeader"), "AES"))
                {
                    // Remove '=' padding for the comparison since we expect URL-safe Base64 
                    string actual = Convert.ToBase64String(subkey.GetEncoded()).TrimEnd('=');
                    string expected = SUBKEY_RESULT_B64.TrimEnd('=');
                    Assert.AreEqual(expected, actual);
                }
            }
        }

        [TestMethod]
        [DisplayName("Test Root Dir Id")]
        public void TestRootDirId()
        {
            Dictionary<int, byte[]> seeds = new Dictionary<int, byte[]> {
                { -1540072521, Base64Url.Decode(TEST_SEED_VALUE_B64) }
            };
            byte[] kdfSalt = Base64Url.Decode(TEST_KDF_SALT_B64);

            using (var masterkeyImpl = new UVFMasterkeyImpl(seeds, kdfSalt, -1540072521, -1540072521))
            {
                byte[] rootDirId = masterkeyImpl.GetRootDirId();
                // Remove '=' padding for the comparison since we expect URL-safe Base64
                string actual = Convert.ToBase64String(rootDirId).TrimEnd('=');
                string expected = ROOT_DIR_ID_B64.TrimEnd('=');
                Assert.AreEqual(expected, actual);
            }
        }

        private static byte[] DeriveExpected(string seed, string context)
            => HKDF.DeriveKey(HashAlgorithmName.SHA512, Base64Url.Decode(seed), 32, Base64Url.Decode(KDF_SALT_B64), Encoding.ASCII.GetBytes(context));
    }
}
