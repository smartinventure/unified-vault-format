using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Jwe;
using UvfLib.Core.Recovery;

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
            UvfMasterkeyPayload original = CreatePayload(seedCount: 3);
            using UvfRecoveryKey key = UvfRecoveryKey.FromPayload(original);

            using UvfRecoveryKey parsed = UvfRecoveryKey.Parse(key.ToWords());
            UvfMasterkeyPayload restored = parsed.ToPayload();

            Assert.AreEqual(key.ToWords(), parsed.ToWords());
            Assert.AreEqual(original.Kdf!.Salt, restored.Kdf!.Salt);
            CollectionAssert.AreEqual(original.Seeds!.Select(s => s.Id).ToList(), restored.Seeds!.Select(s => s.Id).ToList());
            CollectionAssert.AreEqual(original.Seeds!.Select(s => s.Value).ToList(), restored.Seeds!.Select(s => s.Value).ToList());
            Assert.IsFalse(parsed.EncryptFilenames);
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

        [TestMethod]
        public void FromPayload_OtherKdf_ThrowsNotSupported()
        {
            UvfMasterkeyPayload payload = CreatePayload(seedCount: 1);
            payload.Kdf!.Type = "PBKDF2-HMAC-SHA512";

            Assert.ThrowsException<NotSupportedException>(() => UvfRecoveryKey.FromPayload(payload));
        }

        private static UvfMasterkeyPayload CreatePayload(int seedCount)
        {
            var seeds = new List<PayloadSeed>();
            DateTime created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < seedCount; i++)
            {
                byte[] id = new byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(id, i + 1);
                seeds.Add(new PayloadSeed
                {
                    Id = Jose.Base64Url.Encode(id),
                    Value = Jose.Base64Url.Encode(RandomNumberGenerator.GetBytes(32)),
                    Created = created.AddDays(i).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                });
            }

            return new UvfMasterkeyPayload
            {
                Kdf = new PayloadKdf { Type = "HKDF-SHA512", Salt = Jose.Base64Url.Encode(RandomNumberGenerator.GetBytes(32)) },
                Seeds = seeds,
                Config = new UvfLibNetConfig { EncryptFilenames = false },
            };
        }
    }
}
