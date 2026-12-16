using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using UvfLib.Core.Uvf;
using UvfLib.Core.V3;

namespace UvfLib.Tests.Uvf;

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
    public IReadOnlyList<SpecObject> Objects { get; }
    public IReadOnlyList<SpecName> Names { get; }

    private SpecVectors(
        int version,
        string directory,
        byte[] kdfSalt,
        IReadOnlyList<SeedVector> seeds,
        IReadOnlyList<SpecObject> objects,
        IReadOnlyList<SpecName> names)
    {
        Version = version;
        Directory = directory;
        KdfSalt = kdfSalt;
        Seeds = seeds;
        Objects = objects;
        Names = names;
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

        SpecObject[] objects = document.RootElement.GetProperty("objects").EnumerateArray()
            .Select(entry => ReadObject(directory, entry)).ToArray();
        SpecName[] names = document.RootElement.GetProperty("names").EnumerateArray().Select(ReadName).ToArray();
        return new SpecVectors(version, directory, Hex(kdf, "kdfSalt"), seeds, objects, names);
    }

    /// <summary>A master key with the seeds and the salt of the vectors. The first seed is the initial one, the last one the latest.</summary>
    public UVFMasterkeyImpl CreateMasterkey() => new(
        Seeds.ToDictionary(seed => SeedId.Parse(seed.SeedIdBase64Url), seed => seed.Seed),
        KdfSalt,
        SeedId.Parse(Seeds[0].SeedIdBase64Url),
        SeedId.Parse(Seeds[^1].SeedIdBase64Url));

    private static SpecObject ReadObject(string directory, JsonElement entry)
    {
        // Short cleartexts are listed; those of the *.bin files follow the pattern byte[i] = i mod 251.
        byte[] cleartext = entry.TryGetProperty("cleartext", out JsonElement listed)
            ? Convert.FromHexString(listed.GetString()!)
            : Enumerable.Range(0, entry.GetProperty("cleartextLength").GetInt32()).Select(i => (byte)(i % 251)).ToArray();

        byte[] ciphertext = File.ReadAllBytes(Path.Combine(directory, entry.GetProperty("file").GetString()!));
        if (!SHA256.HashData(ciphertext).AsSpan().SequenceEqual(Hex(entry, "ciphertextSha256")))
        {
            throw new InvalidDataException($"The vector file of {entry.GetProperty("cleartextPath")} is damaged.");
        }

        SpecBlock[] blocks = entry.GetProperty("blocks").EnumerateArray()
            .Select(block => new SpecBlock(
                block.GetProperty("index").GetInt64(),
                Hex(block, "blockNonce"),
                block.GetProperty("cleartextLength").GetInt32(),
                block.TryGetProperty("ciphertextSha256", out _)
                    ? Hex(block, "ciphertextSha256")
                    : SHA256.HashData(Hex(block, "ciphertext")),
                Hex(block, "tag")))
            .ToArray();

        return new SpecObject(
            entry.GetProperty("cleartextPath").GetString()!,
            BinaryPrimitives.ReadInt32BigEndian(Hex(entry, "seedId")),
            entry.GetProperty("kdfContext").GetString()!,
            Hex(entry, "header"),
            Hex(entry, "headerNonce"),
            Hex(entry, "fileContentKey"),
            cleartext,
            Hex(entry, "cleartextSha256"),
            ciphertext,
            blocks);
    }

    private static SpecName ReadName(JsonElement entry) => new(
        BinaryPrimitives.ReadInt32BigEndian(Hex(entry, "seedId")),
        Hex(entry, "parentDirId"),
        entry.GetProperty("input").GetString()!,
        entry.GetProperty("cleartextName").GetString()!,
        entry.GetProperty("ciphertextName").GetString()!);

    private static byte[] Hex(JsonElement element, string name)
        => Convert.FromHexString(element.GetProperty(name).GetString()!);
}
