// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System.Runtime.InteropServices;
using System.Text;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;

namespace UvfLib.Master.Exports
{
    public static partial class TitanVaultExports
    {
        /// <summary>More pins than any vault has seeds: guards the multiplication with the digest length.</summary>
        private const int MaxSeedPinCount = 1 << 16;

        /// <summary>Records the failure of a call on the calling thread and returns its code.</summary>
        private static int Fail(int code, string message)
        {
            _lastErrorCode = code;
            _lastError = message;
            return code;
        }

        /// <summary>Like <see cref="Fail(int, string)"/>, with the code and message an exception of the library has.</summary>
        private static int Fail(Exception exception, string operation)
            => Fail(AbiErrorCodes.Of(exception), $"{operation}: {AbiErrorCodes.MessageOf(exception)}");

        /// <summary>A required UTF-8 string argument.</summary>
        /// <exception cref="ArgumentException">It is missing or empty.</exception>
        private static unsafe string Text(byte* bytes, int length, string name)
            => bytes != null && length > 0
                ? Encoding.UTF8.GetString(bytes, length)
                : throw new ArgumentException($"The {name} is missing.", name);

        /// <summary>An optional UTF-8 string argument: NULL and 0 mean none.</summary>
        /// <exception cref="ArgumentException">The length does not fit the pointer.</exception>
        private static unsafe string? OptionalText(byte* bytes, int length, string name)
        {
            if (bytes == null && length == 0)
            {
                return null;
            }

            return Text(bytes, length, name);
        }

        /// <summary>A password as characters, for the caller to clear with <see cref="Clear"/>.</summary>
        /// <exception cref="ArgumentException">It is missing or empty.</exception>
        private static unsafe char[] Password(byte* bytes, int length, string name)
            => GetPasswordChars((IntPtr)bytes, length) ?? throw new ArgumentException($"The {name} is missing.", name);

        /// <summary>A byte argument such as a key.</summary>
        /// <exception cref="ArgumentException">It is missing or empty.</exception>
        private static unsafe byte[] Bytes(byte* bytes, int length, string name)
            => bytes != null && length > 0
                ? new ReadOnlySpan<byte>(bytes, length).ToArray()
                : throw new ArgumentException($"The {name} is missing.", name);

        private static void Clear(char[]? secret)
        {
            if (secret is not null)
            {
                Array.Clear(secret);
            }
        }

        /// <summary>Seed pins: <paramref name="count"/> digests of 32 bytes, back to back. NULL and 0 mean none.</summary>
        /// <exception cref="ArgumentException">The count is negative, too large, or does not fit the pointer.</exception>
        private static unsafe SeedPins ReadPins(byte* pins, int count)
        {
            if (count < 0 || count > MaxSeedPinCount || (count > 0 && pins == null))
            {
                throw new ArgumentException("The seed pins don't fit their count.", nameof(pins));
            }

            var digests = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                digests[i] = new ReadOnlySpan<byte>(pins + (i * UvfSpec.Key32Length), UvfSpec.Key32Length).ToArray();
            }

            return count == 0 ? SeedPins.None : new SeedPins(digests);
        }

        /// <summary>
        /// Hands the digests to the caller in a buffer it frees with titan_vault_free_buffer; nothing if it passed NULL.
        /// </summary>
        private static unsafe int WriteDigests(IReadOnlyList<byte[]> digests, byte** buffer, int* count)
        {
            if (buffer == null || count == null)
            {
                return TITAN_VAULT_SUCCESS;
            }

            int length = digests.Count * UvfSpec.Key32Length;
            byte* copy = (byte*)NativeMemory.Alloc((nuint)Math.Max(length, 1));
            for (int i = 0; i < digests.Count; i++)
            {
                digests[i].CopyTo(new Span<byte>(copy + (i * UvfSpec.Key32Length), UvfSpec.Key32Length));
            }

            *buffer = copy;
            *count = digests.Count;
            return TITAN_VAULT_SUCCESS;
        }

        /// <summary>Sets the out parameters for digests to "none", so that a failed call leaves nothing to free.</summary>
        private static unsafe void ResetDigests(byte** buffer, int* count)
        {
            if (buffer != null)
            {
                *buffer = null;
            }

            if (count != null)
            {
                *count = 0;
            }
        }
    }
}
