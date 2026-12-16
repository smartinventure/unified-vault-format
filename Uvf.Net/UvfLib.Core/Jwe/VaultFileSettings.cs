using System.Security.Cryptography;
using UvfLib.Core.Jwe.Recipients;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.Jwe;

/// <summary>What tests replace in <see cref="UvfVaultFile"/>. The library itself always uses <see cref="Default"/>.</summary>
/// <param name="DrawSeed">Generates a seed. Its result is wiped after use.</param>
/// <param name="MinIterations">
/// Lowest PBES2 iteration count for anything that is written to a file that was read. Every recipient can change the
/// committed count in the payload and could otherwise lower the cost of guessing the admin password.
/// </param>
internal sealed record VaultFileSettings(Func<byte[]> DrawSeed, int MinIterations)
{
    public static VaultFileSettings Default { get; } = new(
        () => RandomNumberGenerator.GetBytes(UvfSpec.SeedLength),
        Pbes2Parameters.DefaultIterations);
}
