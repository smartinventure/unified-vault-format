using System.Text.Json;

namespace UvfLib.Tests.Uvf;

/// <summary>One seed of the upstream test vectors with every value derived from it.</summary>
public sealed record SeedVector(
    byte[] Seed,
    byte[] SeedDigest,
    string SeedIdBase64Url,
    IReadOnlyDictionary<string, byte[]> Subkeys);

/// <summary>Loads the upstream UVF spec test vectors copied to the test output (TestVectors/v1, v2).</summary>
public sealed class SpecVectors
{
    /// <summary>Contexts whose derived keys are listed per seed in vectors.json.</summary>
    public static readonly string[] SubkeyContexts =
        { "fileHeader", "dirHeader", "symlinkHeader", "siv", "hmac", "rootDirId" };

    public int Version { get; }
    public string Directory { get; }
    public byte[] KdfSalt { get; }
    public IReadOnlyList<SeedVector> Seeds { get; }

    private SpecVectors(int version, string directory, byte[] kdfSalt, IReadOnlyList<SeedVector> seeds)
    {
        Version = version;
        Directory = directory;
        KdfSalt = kdfSalt;
        Seeds = seeds;
    }

    public static SpecVectors Load(int version)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "TestVectors", "v" + version);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "vectors.json")));
        JsonElement kdf = document.RootElement.GetProperty("kdf");

        var seeds = new List<SeedVector>();
        foreach (JsonElement entry in kdf.GetProperty("seeds").EnumerateArray())
        {
            var subkeys = new Dictionary<string, byte[]>();
            foreach (string context in SubkeyContexts)
            {
                // rootDirId is only listed for the initial seed.
                if (entry.TryGetProperty(context, out JsonElement value))
                {
                    subkeys[context] = Convert.FromHexString(value.GetString()!);
                }
            }

            seeds.Add(new SeedVector(
                Convert.FromHexString(entry.GetProperty("seed").GetString()!),
                Convert.FromHexString(entry.GetProperty("seedDigest").GetString()!),
                entry.GetProperty("seedIdBase64url").GetString()!,
                subkeys));
        }

        return new SpecVectors(
            version, directory, Convert.FromHexString(kdf.GetProperty("kdfSalt").GetString()!), seeds);
    }
}
