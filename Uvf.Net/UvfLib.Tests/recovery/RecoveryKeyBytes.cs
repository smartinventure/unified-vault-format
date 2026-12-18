using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using UvfLib.Core.Recovery;

namespace UvfLib.Tests.recovery
{
    /// <summary>The binary form of a recovery key, read and written independently of the library.</summary>
    internal static class RecoveryKeyBytes
    {
        private const int ChecksumLength = 4;

        /// <summary>The bytes of the words, with the zero byte that the padding can add.</summary>
        public static byte[] FromWords(string words)
        {
            string bits = string.Concat(words.Split(' ').Select(
                word => RecoveryWordList.TryIndexOf(word, out int index) ? Convert.ToString(index, 2).PadLeft(11, '0') : throw new ArgumentException("No word.")));
            return Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        }

        public static string ToWords(byte[] data)
        {
            string bits = string.Concat(data.Select(value => Convert.ToString(value, 2).PadLeft(8, '0')));
            bits = bits.PadRight((bits.Length + 10) / 11 * 11, '0');
            return string.Join(' ', Enumerable.Range(0, bits.Length / 11).Select(i => RecoveryWordList.WordAt(Convert.ToInt32(bits.Substring(i * 11, 11), 2))));
        }

        /// <summary>The words of a key with any content and a correct checksum.</summary>
        public static string Compose(byte formatVersion, byte specVersion, int threshold, byte[] salt, params byte[][] seeds)
        {
            var body = new List<byte> { formatVersion, specVersion };
            byte[] number = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32BigEndian(number, threshold);
            body.AddRange(number);
            body.AddRange(salt);
            body.Add((byte)(seeds.Length >> 8));
            body.Add((byte)seeds.Length);
            Array.ForEach(seeds, body.AddRange);
            return WithChecksum(body.ToArray());
        }

        public static string WithChecksum(byte[] body) => ToWords(body.Concat(SHA256.HashData(body).Take(ChecksumLength)).ToArray());
    }
}
