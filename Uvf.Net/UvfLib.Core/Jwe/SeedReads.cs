using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>
/// Collects the seeds that <see cref="SeedMapConverter"/> decodes while this object is the innermost one of the calling
/// code. The serializer drops the decoded map if a later member of the payload is wrong, so without this nobody could
/// wipe its seeds. Dispose it as soon as the payload is there; a scope around it sees the same seeds.
/// </summary>
internal sealed class SeedReads : IDisposable
{
    private static readonly AsyncLocal<SeedReads?> s_innermost = new();

    private readonly SeedReads? _outer;
    private readonly List<byte[]> _seeds = new();

    private SeedReads(SeedReads? outer) => _outer = outer;

    /// <summary>The seeds that were decoded so far. They belong to their payloads.</summary>
    public IReadOnlyList<byte[]> Seeds => _seeds;

    public static SeedReads Begin() => s_innermost.Value = new SeedReads(s_innermost.Value);

    /// <summary>Called for every seed that was decoded.</summary>
    public static void Add(byte[] seed)
    {
        for (SeedReads? scope = s_innermost.Value; scope is not null; scope = scope._outer)
        {
            scope._seeds.Add(seed);
        }
    }

    public void Wipe()
    {
        foreach (byte[] seed in _seeds)
        {
            ZeroingOperations.ZeroMemory(seed);
        }
    }

    /// <summary>Ends the scope. It wipes nothing.</summary>
    public void Dispose() => s_innermost.Value = _outer;
}
