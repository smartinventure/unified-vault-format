using UvfLib.Core.Api;
using CryptomatorV8Constants = UvfLib.Core.CryptomatorV8.Constants;

namespace UvfLib.Core.Uvf;

/// <summary>
/// How a file body is cut into AES-GCM blocks (nonce | ciphertext | tag) after the 68-byte header, and the length
/// calculations that follow from it. UVF and Cryptomator v8 share the code that reads and writes files and differ only here.
/// </summary>
/// <param name="CleartextSize">Cleartext bytes in a full block.</param>
/// <param name="BlockNumberBytes">Width of the big-endian block number in the associated data.</param>
/// <param name="HasEofBlock">
/// Whether a file always ends in a block that is not full, if need be an empty one, so that a removed end is noticed.
/// </param>
public sealed record BlockLayout(int CleartextSize, int BlockNumberBytes, bool HasEofBlock)
{
    /// <summary>Header size of both formats.</summary>
    public const int FileHeaderSize = 68;

    /// <summary>Nonce and tag of a block.</summary>
    public const int BlockOverhead = 12 + 16;

    /// <summary>The UVF format AES-256-GCM-32k (spec: file-content-encryption/AES-256-GCM.md).</summary>
    public static readonly BlockLayout Uvf = new(UvfSpec.CleartextBlockSize, UvfSpec.BlockNumberLength, true);

    /// <summary>Cryptomator vault format 8 with the SIV_GCM cipher combination.</summary>
    public static readonly BlockLayout CryptomatorV8 = new(CryptomatorV8Constants.PAYLOAD_SIZE, sizeof(long), false);

    /// <summary>Size of a full block on disk.</summary>
    public int CiphertextSize => CleartextSize + BlockOverhead;

    /// <summary>The largest cleartext whose blocks, including the last one, all have a valid number.</summary>
    public long MaxCleartextLength =>
        BlockNumberBytes == sizeof(uint) ? (1L << 32) * CleartextSize - 1 : long.MaxValue;

    /// <summary>The exact cleartext length of a file. Checks the structure only; the content is not authenticated.</summary>
    /// <exception cref="InvalidCiphertextException">No complete file has this size: it is truncated or damaged.</exception>
    public long CleartextLength(long fileSize)
    {
        long body = fileSize - FileHeaderSize;
        if (body < 0)
        {
            throw new InvalidCiphertextException("The file is shorter than its header.");
        }

        (long fullBlocks, long lastBlockSize) = Math.DivRem(body, CiphertextSize);
        bool endsWithFullBlock = lastBlockSize == 0;
        if (endsWithFullBlock ? HasEofBlock : lastBlockSize < BlockOverhead)
        {
            throw new InvalidCiphertextException("The file does not end in a complete last block. It is truncated or corrupted.");
        }

        long length = CleartextSize * fullBlocks + (endsWithFullBlock ? 0 : lastBlockSize - BlockOverhead);
        if (length > MaxCleartextLength)
        {
            throw new InvalidCiphertextException("The file has more blocks than the format allows.");
        }

        return length;
    }

    /// <summary>
    /// The cleartext length to show in a listing. Never throws, so that a damaged file can still be listed and
    /// deleted: an incomplete last block counts as nothing.
    /// </summary>
    public long CleartextLengthForListing(long fileSize)
    {
        long body = Math.Max(0, fileSize - FileHeaderSize);
        (long fullBlocks, long lastBlockSize) = Math.DivRem(body, CiphertextSize);
        return CleartextSize * fullBlocks + Math.Max(0, lastBlockSize - BlockOverhead);
    }

    /// <summary>The size of the complete file, header and EOF block included, for a cleartext of this length.</summary>
    public long CiphertextLength(long cleartextLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cleartextLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cleartextLength, MaxCleartextLength);

        (long fullBlocks, long rest) = Math.DivRem(cleartextLength, CleartextSize);
        bool hasLastBlock = rest > 0 || HasEofBlock;
        return FileHeaderSize + CiphertextSize * fullBlocks + (hasLastBlock ? BlockOverhead + rest : 0);
    }
}
