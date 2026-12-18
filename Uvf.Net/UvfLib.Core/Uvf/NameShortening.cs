using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using UvfLib.Core.V3;

namespace UvfLib.Core.Uvf;

/// <summary>
/// Maps encrypted names to the names used in the storage (spec: file-name-shortening/README.md). A name above the
/// threshold is stored under its hash, and a sidecar file next to it holds the name itself. No I/O and no keys here.
/// </summary>
public sealed class NameShortening
{
    /// <summary>
    /// The longest name that is written with shortening, and the largest sidecar that is read. A cleartext name of 255
    /// characters needs at most 1032 bytes.
    /// </summary>
    public const int MaxNameBytes = 4096;

    // The limit of common file systems for one part of a path. Only matters if names are stored as they are.
    private const int MaxUnshortenedBytes = 255;
    private const int HashBytes = 20;
    private const int HashLength = 32;
    private const string ShortenedMarker = ".shortened";
    private const string OriginalMarker = ".original";
    private const string Extension = Constants.UVF_FILE_EXT;

    private readonly int _threshold;

    /// <param name="threshold">The vault's <c>nameShorteningThreshold</c>; null or -1 turns shortening off.</param>
    /// <exception cref="ArgumentOutOfRangeException">The threshold is smaller than a shortened name.</exception>
    public NameShortening(int? threshold)
    {
        IsEnabled = threshold is not (null or UvfSpec.NameShorteningDisabled);
        if (IsEnabled && threshold < UvfSpec.MinNameShorteningThreshold)
        {
            throw new ArgumentOutOfRangeException(nameof(threshold));
        }

        _threshold = IsEnabled ? threshold!.Value : int.MaxValue;
    }

    /// <summary>Whether the vault shortens names. If not, no stored name has a special meaning.</summary>
    public bool IsEnabled { get; }

    /// <summary>Whether a name is stored in its shortened form.</summary>
    public bool IsLong(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return IsEnabled && Encoding.UTF8.GetByteCount(name) > _threshold;
    }

    /// <summary>
    /// Whether a name can be stored. A storage may answer a question about a longer name with an error, so it must not
    /// be asked.
    /// </summary>
    public bool CanStore(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Encoding.UTF8.GetByteCount(name) <= (IsEnabled ? MaxNameBytes : MaxUnshortenedBytes);
    }

    /// <summary>The name of the node in the storage.</summary>
    public string StoredName(string name) => IsLong(name) ? NameHash(name) + ShortenedMarker + Extension : name;

    /// <summary>The Base32 form of the first 160 bits of the name's SHA-256.</summary>
    public static string NameHash(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Base32Encoding.ToString(SHA256.HashData(Encoding.UTF8.GetBytes(name))[..HashBytes]);
    }

    /// <summary>The name of the file that holds a long name.</summary>
    public static string SidecarName(string name) => SidecarNameOfHash(NameHash(name));

    /// <summary>The name of the file that holds the long name with this hash.</summary>
    public static string SidecarNameOfHash(string nameHash) => nameHash + OriginalMarker + Extension;

    /// <summary>Whether a stored name is that of a sidecar, or of a copy of one that a sync service made.</summary>
    public static bool IsSidecar(string storedName) => TryParse(storedName, OriginalMarker, out _, out _);

    /// <summary>The stored name of the node that a sidecar belongs to; null if it is a copy or no sidecar.</summary>
    public static string? NodeOfSidecar(string storedName) =>
        TryParse(storedName, OriginalMarker, out string? hash, out string? suffix) && suffix.Length == 0
            ? hash + ShortenedMarker + Extension
            : null;

    /// <summary>Recognizes the stored name of a node with a long name.</summary>
    /// <param name="storedName">A name found in the storage.</param>
    /// <param name="hash">The name hash.</param>
    /// <param name="suffix">What a sync service added to a conflicting copy; otherwise empty.</param>
    public static bool TryParseShortened(string storedName, [NotNullWhen(true)] out string? hash, [NotNullWhen(true)] out string? suffix)
        => TryParse(storedName, ShortenedMarker, out hash, out suffix);

    private static bool TryParse(
        string storedName, string marker, [NotNullWhen(true)] out string? hash, [NotNullWhen(true)] out string? suffix)
    {
        ArgumentNullException.ThrowIfNull(storedName);
        hash = null;
        suffix = null;
        int suffixStart = HashLength + marker.Length;
        if (storedName.Length < suffixStart + Extension.Length
            || !storedName.EndsWith(Extension, StringComparison.Ordinal)
            || string.CompareOrdinal(storedName, HashLength, marker, 0, marker.Length) != 0
            || storedName.AsSpan(0, HashLength).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"))
        {
            return false;
        }

        hash = storedName[..HashLength];
        suffix = storedName[suffixStart..^Extension.Length];
        return true;
    }
}
