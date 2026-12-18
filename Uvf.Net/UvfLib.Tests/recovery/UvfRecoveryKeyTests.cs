using System;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;
using UvfLib.Core.Uvf;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.recovery
{
    [TestClass]
    public class UvfRecoveryKeyTests
    {
        private const int WordsForOneSeed = 56;

        [TestMethod]
        public void ToWords_OneSeed_HasFiftySixWordsFromTheList()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1), UvfSpec.DefaultVersion);

            string[] words = key.ToWords().Split(' ');

            Assert.AreEqual(WordsForOneSeed, words.Length);
            Assert.IsTrue(words.All(word => word.Length >= 3 && word.All(char.IsLower)));
        }

        [TestMethod]
        public void Parse_WordsOfThreeSeeds_RoundTripsSeedsSaltAndOrder()
        {
            UvfPayload original = CreatePayload(seedCount: 3);
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(original, UvfSpec.DefaultVersion);

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(key.ToWords());
            UvfPayload restored = parsed.ToPayload();

            Assert.AreEqual(key.ToWords(), parsed.ToWords());
            Assert.AreEqual(original.KdfSalt, restored.KdfSalt);
            Assert.AreEqual(original.InitialSeed, restored.InitialSeed);
            Assert.AreEqual(original.LatestSeed, restored.LatestSeed);
            CollectionAssert.AreEqual(SeedTexts(original).ToList(), SeedTexts(restored).ToList());
        }

        [TestMethod]
        public void Parse_NumberedUpperCaseAndFourLetterWords_ReadsTheSameKey()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1), UvfSpec.DefaultVersion);
            string[] words = key.ToWords().Split(' ');
            string typed = string.Join("\n", words.Select((word, i) => $"{i + 1}. {(i % 2 == 0 ? word.ToUpperInvariant() : word[..Math.Min(4, word.Length)])},"));

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(typed);

            Assert.AreEqual(key.ToWords(), parsed.ToWords());
        }

        [TestMethod]
        public void Parse_OneWordReplaced_ThrowsFormatException()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1), UvfSpec.DefaultVersion);
            string[] words = key.ToWords().Split(' ');
            words[10] = words[10] == "abandon" ? "ability" : "abandon";

            Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(string.Join(' ', words)));
        }

        [TestMethod]
        public void Parse_WordMissing_ThrowsFormatException()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1), UvfSpec.DefaultVersion);
            string[] words = key.ToWords().Split(' ');

            Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(string.Join(' ', words.Skip(1))));
        }

        [TestMethod]
        public void Parse_UnknownWord_NamesThePositionButNotTheWord()
        {
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(CreatePayload(seedCount: 1), UvfSpec.DefaultVersion);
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

        [TestMethod]
        [DataRow(1, 1, null)]
        [DataRow(3, 1, null)]
        [DataRow(1, 2, null)]
        [DataRow(3, 2, null)]
        [DataRow(1, 2, -1)]
        [DataRow(3, 2, -1)]
        [DataRow(1, 2, 46)]
        [DataRow(3, 2, 46)]
        [DataRow(1, 2, 220)]
        [DataRow(3, 2, 220)]
        [DataRow(300, 2, 220)] // more than fit in one byte
        public void Parse_WordsOfAPayload_RestoresEverythingExceptTheRecipients(int seedCount, int specVersion, int? threshold)
        {
            UvfPayload original = CreatePayload(seedCount, specVersion, threshold);
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(original, specVersion);

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(key.ToWords());
            UvfPayload restored = parsed.ToPayload();

            Assert.AreEqual(seedCount, parsed.SeedCount);
            Assert.AreEqual(specVersion, restored.SpecVersion);
            Assert.AreEqual(threshold, restored.NameShorteningThreshold);
            Assert.AreEqual(UvfSpec.FileFormat, restored.FileFormat);
            Assert.AreEqual(UvfSpec.NameFormat, restored.NameFormat);
            Assert.AreEqual(UvfSpec.KdfName, restored.Kdf);
            Assert.AreEqual(original.KdfSalt, restored.KdfSalt);
            Assert.AreEqual(original.InitialSeed, restored.InitialSeed);
            Assert.AreEqual(original.LatestSeed, restored.LatestSeed);
            CollectionAssert.AreEqual(SeedTexts(original).ToList(), SeedTexts(restored).ToList());
            Assert.AreEqual(0, restored.RecipientDetails.Count);
        }

        [TestMethod]
        [DataRow(1, 1, null, "00000000")]
        [DataRow(1, 2, null, "00000000")]
        [DataRow(3, 2, -1, "FFFFFFFF")]
        [DataRow(1, 2, 46, "0000002E")]
        [DataRow(3, 2, 220, "000000DC")]
        public void ToWords_Binary_HasTheDocumentedLayoutWithoutSeedIds(int seedCount, int specVersion, int? threshold, string thresholdBytes)
        {
            UvfPayload payload = CreatePayload(seedCount, specVersion, threshold);
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(payload, specVersion);

            string actual = Convert.ToHexString(RecoveryKeyBytes.FromWords(key.ToWords()));

            string[] middle = payload.Seeds.Keys.Where(id => id != payload.InitialSeed && id != payload.LatestSeed).ToArray();
            string[] order = new[] { payload.InitialSeed }.Concat(middle).Append(payload.LatestSeed).Distinct().ToArray();
            string body = "02" + specVersion.ToString("X2") + thresholdBytes + Hex(payload.KdfSalt) + seedCount.ToString("X4")
                + string.Concat(order.Select(id => Convert.ToHexString(payload.Seeds[id])));
            string expected = body + Convert.ToHexString(SHA256.HashData(Convert.FromHexString(body)))[..8];
            Assert.AreEqual(expected, actual[..expected.Length]);
            Assert.AreEqual("", actual[expected.Length..].Trim('0'));
            Assert.IsTrue(payload.Seeds.Keys.All(id => !actual.Contains(Hex(id), StringComparison.Ordinal)), "The IDs are derived.");
        }

        [TestMethod]
        [DataRow(2, 45)]
        [DataRow(2, 1)]
        [DataRow(2, -2)]
        [DataRow(2, int.MinValue)]
        [DataRow(1, -1)] // version 1 has no threshold
        [DataRow(1, 220)]
        [DataRow(0, 0)]
        [DataRow(3, 220)]
        public void Parse_ValuesTheValidatorRejects_ThrowsWithoutKeyMaterial(int specVersion, int threshold)
        {
            string message = AssertRejected(RecoveryKeyBytes.Compose(2, (byte)specVersion, threshold, Random32(), Random32())).Message;

            // The same for another key, so it says nothing about the key.
            Assert.AreEqual(message, AssertRejected(RecoveryKeyBytes.Compose(2, (byte)specVersion, threshold, Random32(), Random32())).Message);
        }

        [TestMethod]
        public void Parse_SameSeedTwice_Throws()
        {
            byte[] seed = Random32();

            AssertRejected(RecoveryKeyBytes.Compose(2, 2, 220, Random32(), seed, Random32(), seed));
        }

        [TestMethod]
        public void Parse_NoSeeds_Throws() => AssertRejected(RecoveryKeyBytes.Compose(2, 2, 220, Random32()));

        [TestMethod]
        [DataRow(-1)]
        [DataRow(1)]
        [DataRow(2)]
        [DataRow(33)]
        public void Parse_LengthDoesNotFitTheSeedCount_Throws(int excess)
        {
            byte[] body = RecoveryKeyBytes.FromWords(RecoveryKeyBytes.Compose(2, 2, 220, Random32(), Random32(), Random32()))[..104];

            AssertRejected(RecoveryKeyBytes.WithChecksum(excess < 0 ? body[..^1] : body.Concat(new byte[excess]).ToArray()));
        }

        [TestMethod]
        [DataRow(0, "not a recovery key")]
        [DataRow(1, "before version 2.0")]
        [DataRow(3, "newer version")]
        public void Parse_OtherFormatVersion_SaysSo(int formatVersion, string reason)
        {
            FormatException exception = AssertRejected(RecoveryKeyBytes.Compose((byte)formatVersion, 2, 220, Random32(), Random32()));

            StringAssert.Contains(exception.Message, reason);
        }

        [TestMethod]
        public void Parse_KeyOfFormatVersion1_SaysSo()
        {
            byte[] body = new byte[] { 1, 1, 32 }.Concat(Random32()).Append((byte)1).Concat(new byte[4]).Concat(Random32()).ToArray();

            StringAssert.Contains(AssertRejected(RecoveryKeyBytes.WithChecksum(body)).Message, "before version 2.0");
        }

        [TestMethod]
        public void FromPayload_PayloadOfOtherSpecVersion_Throws()
            => Assert.ThrowsException<ArgumentException>(() => UvfRecoveryKey.FromPayload(CreatePayload(1), specVersion: 1));

        [TestMethod]
        [DataRow("threshold")]
        [DataRow("initial")]
        [DataRow("latest")]
        [DataRow("salt")]
        [DataRow("seed")]
        public void FromPayload_MalformedPayload_Throws(string malformed)
        {
            UvfPayload payload = CreatePayload(2);
            switch (malformed)
            {
                case "threshold":
                    payload.NameShorteningThreshold = 45;
                    break;
                case "initial":
                    payload.InitialSeed = "AAAAAA";
                    break;
                case "latest":
                    payload.LatestSeed = "AAAAAA";
                    break;
                case "salt":
                    payload.KdfSalt = Base64Url.Encode(new byte[31]);
                    break;
                default:
                    payload.Seeds[payload.LatestSeed] = new byte[33];
                    break;
            }

            Assert.ThrowsException<InvalidVaultFileException>(() => UvfRecoveryKey.FromPayload(payload, UvfSpec.DefaultVersion));
        }

        [TestMethod]
        public void Parse_MoreWordsThanAnyKey_ThrowsFormatException()
        {
            // The longest key (65535 seeds) has 1,525,211 words.
            string words = string.Join(' ', Enumerable.Repeat("abandon", 1_525_212));

            FormatException exception = AssertRejected(words);

            StringAssert.Contains(exception.Message, "more words");
        }

        [TestMethod]
        public void Parse_OneHugeToken_ThrowsFormatException()
        {
            FormatException exception = AssertRejected("abandon " + new string('a', 10_000_000));

            StringAssert.Contains(exception.Message, "Word 2");
        }

        private static FormatException AssertRejected(string words)
        {
            var exception = Assert.ThrowsException<FormatException>(() => UvfRecoveryKey.Parse(words));
            Assert.IsNull(exception.InnerException);
            Assert.IsFalse(UvfRecoveryKey.TryParse(words, out _));
            return exception;
        }

        private static byte[] Random32() => RandomNumberGenerator.GetBytes(32);

        private static string Hex(string base64Url) => Convert.ToHexString(Base64Url.Decode(base64Url));

        private static UvfPayload CreatePayload(int seedCount, int specVersion = UvfSpec.DefaultVersion, int? threshold = null)
        {
            byte[] salt = Random32();
            var payload = new UvfPayload { SpecVersion = specVersion, NameShorteningThreshold = threshold, KdfSalt = Base64Url.Encode(salt) };
            for (int i = 0; i < seedCount; i++)
            {
                byte[] seed = RandomNumberGenerator.GetBytes(32);
                string id = SeedId.ToText(SeedId.FromDigest(SeedId.Digest(seed, salt)));
                payload.Seeds[id] = seed;
                payload.InitialSeed = i == 0 ? id : payload.InitialSeed;
                payload.LatestSeed = id;
            }

            return payload;
        }
    }
}
