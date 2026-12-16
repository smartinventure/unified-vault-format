namespace UvfLib.Tests.Uvf;

/// <summary>
/// A file in memory that several handles have open at once. One write can be made to stall half done, and a test can
/// act at exactly that moment, so races between handles are tested without threads or delays.
/// </summary>
internal sealed class SharedFile
{
    private readonly MemoryStream _content = new();
    private Action? _finishWrite;

    public SharedFile(byte[] content) => _content.Write(content);

    /// <summary>Runs once, in the middle of the next write. The write ends with it or with <see cref="FinishWrite"/>.</summary>
    public Action? WhileHalfWritten { get; set; }

    /// <summary>Runs after each change of the file.</summary>
    public Action? Changed { get; set; }

    /// <summary>Runs before each look at the length.</summary>
    public Action? LengthRequested { get; set; }

    public int Writes { get; private set; }

    public long Length
    {
        get
        {
            LengthRequested?.Invoke();
            return _content.Length;
        }
    }

    public Stream Open() => new SharedFileStream(this);

    public byte[] ToArray() => _content.ToArray();

    public void Replace(byte[] content)
    {
        _content.SetLength(0);
        Store(0, content);
    }

    public void SetLength(long length)
    {
        _content.SetLength(length);
        Changed?.Invoke();
    }

    public int Read(long position, Span<byte> buffer)
    {
        _content.Position = position;
        return _content.Read(buffer);
    }

    public void Write(long position, byte[] data)
    {
        Writes++;
        Action? whileHalfWritten = WhileHalfWritten;
        if (whileHalfWritten != null)
        {
            WhileHalfWritten = null;
            int half = data.Length / 2;
            Store(position, data[..half]);
            _finishWrite = () => Store(position + half, data[half..]);
            whileHalfWritten();
            FinishWrite();
        }
        else
        {
            Store(position, data);
        }

        Changed?.Invoke();
    }

    public void FinishWrite()
    {
        Action? finish = _finishWrite;
        _finishWrite = null;
        finish?.Invoke();
    }

    private void Store(long position, byte[] data)
    {
        _content.Position = position;
        _content.Write(data);
    }
}
