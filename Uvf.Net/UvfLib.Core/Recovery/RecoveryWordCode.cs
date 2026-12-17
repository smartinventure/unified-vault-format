using System.Text.RegularExpressions;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Recovery
{
    /// <summary>Writes bytes as 11-bit words of the BIP-0039 English list, padded with zero bits, and reads them back.</summary>
    internal static partial class RecoveryWordCode
    {
        private const int BitsPerByte = 8;
        private const int WordMask = (1 << RecoveryWordList.BitsPerWord) - 1;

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
        /// <exception cref="FormatException">There are no words, or one is not in the list, or the padding is not zero.</exception>
        public static byte[] Decode(string text)
        {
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
