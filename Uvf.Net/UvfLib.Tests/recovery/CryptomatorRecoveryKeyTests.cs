using System;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
using UvfLib.Core.Recovery;

namespace UvfLib.Tests.recovery
{
    /// <summary>
    /// The keys have to be interchangeable with Cryptomator's, so the fixed keys below are the ones
    /// from Cryptomator's own RecoveryKeyFactoryTest.
    /// </summary>
    [TestClass]
    public class CryptomatorRecoveryKeyTests
    {
        private const string CryptomatorTestKey =
            "pathway lift abuse plenty export texture gentleman landscape beyond ceiling around leaf cafe charity " +
            "border breakdown victory surely computer cat linger restrict infer crowd live computer true written amazed " +
            "investor boot depth left theory snow whereby terminal weekly reject happiness circuit partial cup ad";

        private const string CryptomatorTestKeyWithWrongChecksum =
            "pathway lift abuse plenty export texture gentleman landscape beyond ceiling around leaf cafe charity " +
            "border breakdown victory surely computer cat linger restrict infer crowd live computer true written amazed " +
            "investor boot depth left theory snow whereby terminal weekly reject happiness circuit partial cup wrong";

        [TestMethod]
        public void Parse_KeyFromCryptomatorsTests_WritesTheSameWordsBack()
        {
            using CryptomatorRecoveryKey key = CryptomatorRecoveryKey.Parse(CryptomatorTestKey);

            Assert.AreEqual(CryptomatorTestKey, key.ToWords());
        }

        [TestMethod]
        public void Parse_KeyFromCryptomatorsTestsWithWrongChecksum_ThrowsFormatException()
        {
            Assert.ThrowsException<FormatException>(() => CryptomatorRecoveryKey.Parse(CryptomatorTestKeyWithWrongChecksum));
        }

        [TestMethod]
        public void Parse_TooFewWords_ThrowsFormatException()
        {
            Assert.ThrowsException<FormatException>(() => CryptomatorRecoveryKey.Parse("pathway lift"));
        }

        [TestMethod]
        public void Parse_UnknownWord_ThrowsWithoutRepeatingTheWord()
        {
            string withUnknownWord = "schweinehund " + string.Join(' ', CryptomatorTestKey.Split(' ').Skip(1));

            var thrown = Assert.ThrowsException<FormatException>(() => CryptomatorRecoveryKey.Parse(withUnknownWord));

            Assert.IsFalse(thrown.Message.Contains("schweinehund", StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void Parse_NumberedUppercaseRowsFromADocument_ReadsTheKey()
        {
            string[] words = CryptomatorTestKey.Split(' ');
            string document = string.Join("\r\n", words.Select((word, index) => $"{index + 1}. {word.ToUpperInvariant()}"));

            using CryptomatorRecoveryKey key = CryptomatorRecoveryKey.Parse(document);

            Assert.AreEqual(CryptomatorTestKey, key.ToWords());
        }

        [TestMethod]
        public void FromMasterkey_RandomKey_HasFortyFourWordsAndRoundTripsTheMasterkey()
        {
            byte[] raw = RandomNumberGenerator.GetBytes(64);
            using var masterkey = new PerpetualMasterkey(raw);
            using CryptomatorRecoveryKey key = CryptomatorRecoveryKey.FromMasterkey(masterkey);

            string words = key.ToWords();
            using CryptomatorRecoveryKey parsed = CryptomatorRecoveryKey.Parse(words);
            using PerpetualMasterkey restored = parsed.ToMasterkey();

            Assert.AreEqual(CryptomatorRecoveryKey.WordCount, words.Split(' ').Length);
            CollectionAssert.AreEqual(raw, restored.GetRaw());
        }

        [TestMethod]
        public void TryParse_Garbage_ReturnsFalse()
        {
            Assert.IsFalse(CryptomatorRecoveryKey.TryParse("Backpfeifengesicht Schweinehund", out var key));
            Assert.IsNull(key);
        }
    }
}
