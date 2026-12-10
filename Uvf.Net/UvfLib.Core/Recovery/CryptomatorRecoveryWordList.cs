// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Core.Recovery
{
    /// <summary>
    /// The 4096 words of Cryptomator's recovery keys (see CryptomatorRecoveryWords.LICENSE.txt).
    /// Each word carries 12 bits. The list must stay exactly as Cryptomator ships it, or keys stop
    /// being interchangeable with Cryptomator.
    /// </summary>
    internal static class CryptomatorRecoveryWordList
    {
        public const int BitsPerWord = 12;
        private const int WordCount = 1 << BitsPerWord;
        private const string ResourceName = "UvfLib.Core.Recovery.CryptomatorRecoveryWords.english.txt";

        private static readonly Lazy<WordTable> Table = new(Load);

        public static string WordAt(int index) => Table.Value.Words[index];

        public static bool TryIndexOf(string word, out int index) =>
            Table.Value.Indexes.TryGetValue(word.Trim().ToLowerInvariant(), out index);

        private static WordTable Load()
        {
            using Stream stream = typeof(CryptomatorRecoveryWordList).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Embedded word list '{ResourceName}' is missing.");
            using var reader = new StreamReader(stream);
            string[] words = reader.ReadToEnd()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length != WordCount)
            {
                throw new InvalidOperationException($"Embedded word list has {words.Length} words, expected {WordCount}.");
            }

            var indexes = new Dictionary<string, int>(WordCount, StringComparer.Ordinal);
            for (int i = 0; i < words.Length; i++)
            {
                indexes.Add(words[i], i);
            }

            return new WordTable(words, indexes);
        }

        private sealed record WordTable(string[] Words, Dictionary<string, int> Indexes);
    }
}
