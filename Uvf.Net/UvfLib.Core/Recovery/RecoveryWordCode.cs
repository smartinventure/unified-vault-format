using System.Text.RegularExpressions;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Recovery
{
    /// <summary>Writes bytes as 11-bit words of the BIP-0039 English list, padded with zero bits, and reads them back.</summary>
    internal static partial class RecoveryWordCode
    {
        private const int BitsPerByte = 8;
        private const int WordMask = (1 << RecoveryWordList.BitsPerWord) - 1;

        // As many words as the longest key has; a list number may stand before each.
        private const int MaxWords =
            ((UvfRecoveryKeyFormat.MaxLength * BitsPerByte) + RecoveryWordList.BitsPerWord - 1) / RecoveryWordList.BitsPerWord;

        // No word or list number of a key is longer.
        private const int MaxTokenLength = 16;

        /// <summary>The words, separated by single spaces.</summary>
        public static string Encode(ReadOnlySpan<byte> data)
        {
            var words = new List<string>((data.Length * BitsPerByte / RecoveryWordList.BitsPerWord) + 1);
            int accumulator = 0;
            int bitCount = 0;
            foreach (byte value in data)
            {
                accumulator = (accumulator << BitsPerByte) | value;
                bitCount += BitsPerByte;
                while (bitCount >= RecoveryWordList.BitsPerWord)
                {
                    bitCount -= RecoveryWordList.BitsPerWord;
                    words.Add(RecoveryWordList.WordAt((accumulator >> bitCount) & WordMask));
                    accumulator &= (1 << bitCount) - 1;
                }
            }

            if (bitCount > 0)
            {
                words.Add(RecoveryWordList.WordAt((accumulator << (RecoveryWordList.BitsPerWord - bitCount)) & WordMask));
            }

            return string.Join(' ', words);
        }

        /// <summary>
        /// The bytes of the words; the padding can add a zero byte. Separators, list numbers such as "7." and case are
        /// ignored, and a word may be shortened to its first four letters. The caller wipes the result.
        /// </summary>
        /// <exception cref="FormatException">
        /// There are no words, or one is not in the list, or the padding is not zero, or there are more words than any key
        /// has.
        /// </exception>
        public static byte[] Decode(string text)
        {
            EnsureNotTooLong(text);
            string[] tokens = WordSeparator().Split(text.Trim())
                .Where(token => token.Length > 0 && !ListNumber().IsMatch(token))
                .ToArray();
            if (tokens.Length == 0)
            {
                throw new FormatException("The recovery key is empty.");
            }

            byte[] data = new byte[(long)tokens.Length * RecoveryWordList.BitsPerWord / BitsPerByte];
            try
            {
                Decode(tokens, data);
                return data;
            }
            catch
            {
                ZeroingOperations.ZeroMemory(data);
                throw;
            }
        }

        // Counts before anything is allocated, so that a huge input fails at once instead of exhausting the memory.
        private static void EnsureNotTooLong(string text)
        {
            int words = 0;
            int numbers = 0;
            int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                bool isSeparator = i == text.Length || char.IsWhiteSpace(text[i]) || text[i] is ',' or ';';
                if (!isSeparator)
                {
                    start = start < 0 ? i : start;
                    continue;
                }

                if (start < 0)
                {
                    continue;
                }

                ReadOnlySpan<char> token = text.AsSpan(start, i - start);
                start = -1;
                if (token.Length > MaxTokenLength)
                {
                    throw new FormatException($"Word {words + 1} of the recovery key is not a recovery key word.");
                }

                if (IsListNumber(token))
                {
                    numbers++;
                }
                else
                {
                    words++;
                }

                if (words > MaxWords || numbers > MaxWords)
                {
                    throw new FormatException("The recovery key has more words than any recovery key.");
                }
            }
        }

        // The same as ListNumber(), without a string.
        private static bool IsListNumber(ReadOnlySpan<char> token)
        {
            ReadOnlySpan<char> digits = token.Length > 1 && token[^1] is '.' or ')' or ':' ? token[..^1] : token;
            return digits.Length > 0 && !digits.ContainsAnyExcept("0123456789");
        }

        private static void Decode(string[] words, byte[] data)
        {
            int length = 0;
            int accumulator = 0;
            int bitCount = 0;
            for (int i = 0; i < words.Length; i++)
            {
                if (!RecoveryWordList.TryIndexOf(words[i], out int index))
                {
                    throw new FormatException($"Word {i + 1} of the recovery key is not a recovery key word.");
                }

                accumulator = (accumulator << RecoveryWordList.BitsPerWord) | index;
                bitCount += RecoveryWordList.BitsPerWord;
                while (bitCount >= BitsPerByte)
                {
                    bitCount -= BitsPerByte;
                    data[length++] = (byte)(accumulator >> bitCount);
                    accumulator &= (1 << bitCount) - 1;
                }
            }

            if (accumulator != 0)
            {
                throw new FormatException(UvfRecoveryKeyFormat.IncompleteMessage);
            }
        }

        [GeneratedRegex(@"[\s,;]+")]
        private static partial Regex WordSeparator();

        [GeneratedRegex(@"^\d+[.):]?$")]
        private static partial Regex ListNumber();
    }
}
