using System.Buffers.Binary;
using System.Security.Cryptography;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Recovery
{
    /// <summary>The binary form of <see cref="UvfRecoveryKey"/>, described there. Numbers are big-endian.</summary>
    internal static class UvfRecoveryKeyFormat
    {
        public const string IncompleteMessage = "The recovery key is incomplete or contains a wrong word.";

        /// <summary>As many as the seed count can express.</summary>
        public const int MaxSeeds = ushort.MaxValue;

        private const byte FormatVersion = 2;
        private const byte OldFormatVersion = 1;
        private const int AbsentThreshold = 0; // not allowed as a threshold

        private const int SpecVersionOffset = 1;
        private const int ThresholdOffset = SpecVersionOffset + 1;
        private const int SaltOffset = ThresholdOffset + sizeof(int);
        private const int SeedCountOffset = SaltOffset + UvfSpec.KdfSaltLength;
        private const int SeedsOffset = SeedCountOffset + sizeof(ushort);
        private const int ChecksumLength = 4;
        private const int MaxPaddingLength = 1;

        /// <summary>The most bytes the words of a key can stand for: all seeds, the checksum and a padding byte.</summary>
        public const int MaxLength = SeedsOffset + (MaxSeeds * UvfSpec.SeedLength) + ChecksumLength + MaxPaddingLength;

        /// <summary>The caller wipes the result.</summary>
        public static byte[] Write(int specVersion, int? threshold, byte[] kdfSalt, IReadOnlyList<byte[]> seeds)
        {
            int bodyLength = SeedsOffset + (seeds.Count * UvfSpec.SeedLength);
            byte[] data = new byte[bodyLength + ChecksumLength];
            data[0] = FormatVersion;
            data[SpecVersionOffset] = checked((byte)specVersion);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(ThresholdOffset), threshold ?? AbsentThreshold);
            kdfSalt.CopyTo(data, SaltOffset);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(SeedCountOffset), checked((ushort)seeds.Count));
            for (int i = 0; i < seeds.Count; i++)
            {
                seeds[i].CopyTo(data, SeedsOffset + (i * UvfSpec.SeedLength));
            }

            WriteChecksum(data.AsSpan(0, bodyLength), data.AsSpan(bodyLength));
            return data;
        }

        /// <param name="data">The bytes of the words, which can end in a zero byte from the padding.</param>
        /// <exception cref="FormatException">This is not a complete key of this format, or one with values that no vault can have.</exception>
        public static UvfRecoveryKey Read(ReadOnlySpan<byte> data)
        {
            EnsureFormatVersion(data);
            ReadOnlySpan<byte> body = ReadBody(data);
            int specVersion = body[SpecVersionOffset];
            int storedThreshold = BinaryPrimitives.ReadInt32BigEndian(body[ThresholdOffset..]);
            int? threshold = storedThreshold == AbsentThreshold ? null : storedThreshold;
            if (!UvfSpec.SupportedVersions.Contains(specVersion))
            {
                throw new FormatException("This recovery key belongs to a vault with a version of the format that is not supported.");
            }

            if (!UvfPayloadValidator.IsNameShorteningThresholdAllowed(specVersion, threshold))
            {
                throw new FormatException("The recovery key contains a threshold for name shortening that is not allowed.");
            }

            var seeds = new List<byte[]>();
            for (int offset = SeedsOffset; offset < body.Length; offset += UvfSpec.SeedLength)
            {
                seeds.Add(body.Slice(offset, UvfSpec.SeedLength).ToArray());
            }

            var recoveryKey = new UvfRecoveryKey(specVersion, threshold, body.Slice(SaltOffset, UvfSpec.KdfSaltLength).ToArray(), seeds);
            if (!recoveryKey.HasDistinctSeedIds())
            {
                recoveryKey.Dispose();
                throw new FormatException("The recovery key contains two seeds with the same ID.");
            }

            return recoveryKey;
        }

        private static void EnsureFormatVersion(ReadOnlySpan<byte> data)
        {
            if (data.Length > 0 && data[0] == OldFormatVersion)
            {
                throw new FormatException(
                    "This recovery key was made before version 2.0, whose vaults and recovery keys can no longer be read, or its first word is wrong.");
            }

            if (data.Length > 0 && data[0] != FormatVersion)
            {
                throw new FormatException("This recovery key was made by a newer version or is not a recovery key.");
            }
        }

        // Everything before the checksum, once that and the length are right.
        private static ReadOnlySpan<byte> ReadBody(ReadOnlySpan<byte> data)
        {
            if (data.Length < SeedsOffset)
            {
                throw new FormatException(IncompleteMessage);
            }

            int seedCount = BinaryPrimitives.ReadUInt16BigEndian(data[SeedCountOffset..]);
            int bodyLength = SeedsOffset + (seedCount * UvfSpec.SeedLength);
            int paddingLength = data.Length - bodyLength - ChecksumLength;
            if (seedCount == 0 || paddingLength is not (0 or 1) || (paddingLength == 1 && data[^1] != 0))
            {
                throw new FormatException(IncompleteMessage);
            }

            Span<byte> checksum = stackalloc byte[ChecksumLength];
            WriteChecksum(data[..bodyLength], checksum);
            return ZeroingOperations.FixedTimeEquals(checksum, data.Slice(bodyLength, ChecksumLength))
                ? data[..bodyLength]
                : throw new FormatException(IncompleteMessage);
        }

        private static void WriteChecksum(ReadOnlySpan<byte> body, Span<byte> destination)
            => SHA256.HashData(body).AsSpan(0, ChecksumLength).CopyTo(destination);
    }
}
