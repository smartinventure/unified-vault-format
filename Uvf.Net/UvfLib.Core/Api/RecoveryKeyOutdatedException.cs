namespace UvfLib.Core.Api;

/// <summary>
/// The recovery key lacks a seed that the vault uses: it was created before the last key change. Nothing was written. With
/// this key, some files in the vault could never be read again. Use the recovery key that was created after the change.
/// </summary>
/// <remarks>
/// The seed ID in a file is not protected against damage, so a damaged file can look like this, too. If no newer recovery
/// key exists, or only a few files are affected, move them out of the vault's folder and repeat the recovery.
/// </remarks>
public sealed class RecoveryKeyOutdatedException : CryptoException
{
    private const string Reason = "This recovery key was created before the last key change.";

    /// <summary>A pinned seed is not in the recovery key.</summary>
    public RecoveryKeyOutdatedException()
        : base($"{Reason} A seed that was used in this vault before is missing in it.")
    {
        ExampleFiles = Array.Empty<string>();
    }

    /// <summary>Files in the vault need a seed that is not in the recovery key.</summary>
    /// <param name="affectedFileCount">How many.</param>
    /// <param name="exampleFiles">The paths of a few of them, see <see cref="ExampleFiles"/>.</param>
    public RecoveryKeyOutdatedException(long affectedFileCount, IReadOnlyList<string> exampleFiles)
        : base($"{Reason} Encrypted files that need a newer one: {affectedFileCount}, for example {string.Join(", ", exampleFiles)}. " +
            "If they are damaged, move them out of the vault's folder and try again.")
    {
        AffectedFileCount = affectedFileCount;
        ExampleFiles = exampleFiles;
    }

    /// <summary>The number of files that need a missing seed; 0 if only a pinned seed is missing.</summary>
    public long AffectedFileCount { get; }

    /// <summary>A few of these files, with their encrypted names, relative to the vault's folder.</summary>
    public IReadOnlyList<string> ExampleFiles { get; }
}
