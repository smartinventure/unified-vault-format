namespace UvfLib.Core.Uvf;

/// <summary>Constants of the Unified Vault Format specification (https://github.com/encryption-alliance/unified-vault-format).</summary>
public static class UvfSpec
{
    /// <summary>Spec versions this library reads.</summary>
    public static readonly IReadOnlyList<int> SupportedVersions = new[] { 1, 2 };

    /// <summary>Spec version written for new vaults.</summary>
    public const int DefaultVersion = 2;

    /// <summary>First spec version that defines nameShorteningThreshold. In older files the member is an unknown one.</summary>
    public const int NameShorteningVersion = 2;

    /// <summary>Payload member that turns on file name shortening.</summary>
    public const string NameShorteningThresholdMember = "nameShorteningThreshold";

    /// <summary>Smallest threshold for file name shortening: the length of "{hash}.shortened.uvf".</summary>
    public const int MinNameShorteningThreshold = 46;

    /// <summary>Threshold that turns file name shortening off explicitly.</summary>
    public const int NameShorteningDisabled = -1;

    /// <summary>Threshold for new vaults, the value the specification recommends.</summary>
    public const int DefaultNameShorteningThreshold = 220;

    /// <summary>The only file format of spec versions 1 and 2.</summary>
    public const string FileFormat = "AES-256-GCM-32k";

    /// <summary>The only name format of spec versions 1 and 2.</summary>
    public const string NameFormat = "AES-SIV-512-B64URL";

    /// <summary>The only key derivation function of spec versions 1 and 2.</summary>
    public const string KdfName = "HKDF-SHA512";

    /// <summary>Length of the vault's kdfSalt in bytes.</summary>
    public const int KdfSaltLength = 32;

    /// <summary>KDF context for the seed digest the seed ID is taken from.</summary>
    public const string SeedDigestContext = "seedDigest";

    /// <summary>KDF context for the root directory ID.</summary>
    public const string RootDirIdContext = "rootDirId";

    /// <summary>KDF context for the header key of regular files.</summary>
    public const string FileHeaderContext = "fileHeader";

    /// <summary>KDF context for the header key of directory metadata.</summary>
    public const string DirHeaderContext = "dirHeader";

    /// <summary>KDF context for the header key of symlink metadata.</summary>
    public const string SymlinkHeaderContext = "symlinkHeader";

    /// <summary>KDF context for the AES-SIV encryption key (first half of the 64 bytes).</summary>
    public const string SivContext = "siv";

    /// <summary>KDF context for the AES-SIV MAC key.</summary>
    public const string HmacContext = "hmac";

    /// <summary>Output length of the 32-byte contexts.</summary>
    public const int Key32Length = 32;

    /// <summary>Output length of the 64-byte contexts.</summary>
    public const int Key64Length = 64;

    /// <summary>Length of a seed in bytes.</summary>
    public const int SeedLength = 32;

    /// <summary>Length of a seed ID in bytes.</summary>
    public const int SeedIdLength = 4;

    /// <summary>Cleartext bytes in a full content block of the AES-256-GCM-32k format.</summary>
    public const int CleartextBlockSize = 32740;

    /// <summary>Length of the block number in a block's associated data (unsigned big-endian).</summary>
    public const int BlockNumberLength = 4;

    /// <summary>Prefix of every vendor-specific name this library adds to UVF structures.</summary>
    public const string VendorPrefix = "io.speedbits.uvf.";
}
