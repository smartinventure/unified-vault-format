namespace UvfLib.Tests.Uvf;

/// <summary>A disk that is full at <see cref="DiskSize"/>: a write past it stores what fits and then fails.</summary>
internal sealed class FullDiskStream : MemoryStream
{
    public long DiskSize { get; set; } = long.MaxValue;

    /// <summary>Whether a file can be made shorter.</summary>
    public bool CanBeCut { get; set; } = true;

    public bool CanBeFlushed { get; set; } = true;

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        int fitting = (int)Math.Clamp(DiskSize - Position, 0, buffer.Length);
        base.Write(buffer[..fitting].ToArray(), 0, fitting);
        if (fitting < buffer.Length)
        {
            throw new IOException("No space left on device");
        }
    }

    public override void SetLength(long value)
    {
        if (!CanBeCut && value < Length)
        {
            throw new IOException("Input/output error");
        }

        base.SetLength(value);
    }

    public override void Flush()
    {
        if (!CanBeFlushed)
        {
            throw new IOException("Input/output error");
        }
    }
}
