using System;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;
using UvfLib.Core.Uvf;

namespace UvfLib.Tests.recovery
{
    [TestClass]
    public class UvfRecoveryKeyTests
    {
        private const int WordsForOneSeed = 56;

        [TestMethod]
        public void ToWords_OneSeed_HasFiftySixWordsFromTheList()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1));

            string[] words = key.ToWords().Split(' ');

            Assert.AreEqual(WordsForOneSeed, words.Length);
            Assert.IsTrue(words.All(word => word.Length >= 3 && word.All(char.IsLower)));
        }

        [TestMethod]
        public void Parse_WordsOfThreeSeeds_RoundTripsSeedsSaltAndOrder()
        {
            UvfPayload original = CreatePayload(seedCount: 3);
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(original);

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(key.ToWords());
            UvfPayload restored = parsed.ToPayload();

            Assert.AreEqual(key.ToWords(), parsed.ToWords());
            Assert.AreEqual(original.KdfSalt, restored.KdfSalt);
            Assert.AreEqual(original.InitialSeed, restored.InitialSeed);
            Assert.AreEqual(original.LatestSeed, restored.LatestSeed);
            CollectionAssert.AreEqual(original.Seeds.ToList(), restored.Seeds.ToList());
        }

        [TestMethod]
        public void Parse_NumberedUpperCaseAndFourLetterWords_ReadsTheSameKey()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1));
            string[] words = key.ToWords().Split(' ');
            string typed = string.Join("\n", words.Select((word, i) => $"{i + 1}. {(i % 2 == 0 ? word.ToUpperInvariant() : word[..Math.Min(4, word.Length)])},"));

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(typed);

            Assert.AreEqual(key.ToWords(), parsed.ToWords());
        }

        [TestMethod]
        public void Parse_OneWordReplaced_ThrowsFormatException()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1));
            string[] words = key.ToWords().Split(' ');
            words[10] = words[10] == "abandon" ? "ability" : "abandon";

            Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(string.Join(' ', words)));
        }

        [TestMethod]
        public void Parse_WordMissing_ThrowsFormatException()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1));
            string[] words = key.ToWords().Split(' ');

            Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(string.Join(' ', words.Skip(1))));
        }

        [TestMethod]
        public void Parse_UnknownWord_NamesThePositionButNotTheWord()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1));
            string[] words = key.ToWords().Split(' ');
            words[2] = "notaword";

            var exception = Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(string.Join(' ', words)));

            StringAssert.Contains(exception.Message, "Word 3");
            Assert.IsFalse(exception.Message.Contains("notaword", StringComparison.Ordinal));
            Assert.IsFalse(exception.Message.Contains(words[0], StringComparison.Ordinal));
        }

        [TestMethod]
        public void TryParse_Empty_ReturnsFalse()
        {
            Assert.IsFalse(UvfRecoveryKey.TryParse("   ", out UvfRecoveryKey? key));
            Assert.IsNull(key);
        }

        private static UvfPayload CreatePayload(int seedCount)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            var payload = new UvfPayload { KdfSalt = Base64Url.Encode(salt) };
            for (int i = 0; i < seedCount; i++)
            {
                byte[] seed = RandomNumberGenerator.GetBytes(32);
                string id = SeedId.ToText(SeedId.FromDigest(SeedId.Digest(seed, salt)));
                payload.Seeds[id] = Base64Url.Encode(seed);
                payload.InitialSeed = i == 0 ? id : payload.InitialSeed;
                payload.LatestSeed = id;
            }

            return payload;
        }
    }
}
