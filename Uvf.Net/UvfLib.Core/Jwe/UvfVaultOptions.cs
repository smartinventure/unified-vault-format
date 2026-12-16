using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>Properties of a new vault.</summary>
/// <param name="SpecVersion">The version of the specification.</param>
/// <param name="NameShorteningThreshold">
/// Threshold for file name shortening in bytes. Null or -1: names are not shortened. Must be null for a spec version
/// without shortening.
/// </param>
/// <param name="Kdf">
/// Key derivation for the admin password. Named password users always get PBES2, because that is what every application
/// can open.
/// </param>
public sealed record UvfVaultOptions(int SpecVersion, int? NameShorteningThreshold, KeyDerivationParameters Kdf)
{
    /// <summary>What new vaults normally use.</summary>
    public static UvfVaultOptions Default
        => new(UvfSpec.DefaultVersion, UvfSpec.DefaultNameShorteningThreshold, KeyDerivationParameters.Default());
}
