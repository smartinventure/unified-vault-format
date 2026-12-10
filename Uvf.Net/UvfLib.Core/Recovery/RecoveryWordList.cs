// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Core.Recovery
{
    /// <summary>
    /// The 2048 English words of BIP-0039 (MIT License, see RecoveryWords.LICENSE.txt). Each word
    /// carries 11 bits, and every word is unique in its first four letters, so a word can also be
    /// typed as just those four letters.
    /// </summary>
    internal static class RecoveryWordList
    {
        public const int BitsPerWord = 11;
        public const int PrefixLength = 4;
        private const int WordCount = 1 << BitsPerWord;
        private const string ResourceName = "UvfLib.Core.Recovery.RecoveryWords.english.txt";

        private static readonly Lazy<WordTable> Table = new(Load);

        public static string WordAt(int index) => Table.Value.Words[index];

        public static bool TryIndexOf(string word, out int index)
        {
            string normalized = word.Trim().ToLowerInvariant();
            if (Table.Value.Indexes.TryGetValue(normalized, out index))
            {
                return true;
            }

            return normalized.Length == PrefixLength && Table.Value.PrefixIndexes.TryGetValue(normalized, out index);
        }

        private static WordTable Load()
        {
            using Stream stream = typeof(RecoveryWordList).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Embedded word list '{ResourceName}' is missing.");
            using var reader = new StreamReader(stream);
            string[] words = reader.ReadToEnd()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length != WordCount)
            {
                throw new InvalidOperationException($"Embedded word list has {words.Length} words, expected {WordCount}.");
            }

            var indexes = new Dictionary<string, int>(WordCount, StringComparer.Ordinal);
            var prefixIndexes = new Dictionary<string, int>(WordCount, StringComparer.Ordinal);
            for (int i = 0; i < words.Length; i++)
            {
                indexes.Add(words[i], i);
                if (words[i].Length > PrefixLength)
                {
                    prefixIndexes.Add(words[i][..PrefixLength], i);
                }
            }

            return new WordTable(words, indexes, prefixIndexes);
        }

        private sealed record WordTable(string[] Words, Dictionary<string, int> Indexes, Dictionary<string, int> PrefixIndexes);
    }
}
