using UvfLib.Core.Common;
using UvfLib.Core.Uvf;
using ZeroingOperations = System.Security.Cryptography.CryptographicOperations;

namespace UvfLib.Core.Jwe;

/// <summary>Adds seeds to a payload.</summary>
internal static class SeedRotation
{
    /// <summary>
    /// Adds a seed and makes it the latest one. Seeds are append-only: if the ID is already taken, another seed is drawn
    /// (implementation-notes.md, "Writing"). The payload gets a copy; the results of <paramref name="drawSeed"/> are wiped.
    /// </summary>
    public static void AddSeed(UvfPayload payload, Func<byte[]> drawSeed)
    {
        byte[] kdfSalt = JsonMembers.DecodeBytes(payload.KdfSalt, "kdfSalt");
        bool isAdded;
        do
        {
            byte[] seed = drawSeed();
            string id = SeedId.ToText(SeedId.FromDigest(SeedId.Digest(seed, kdfSalt)));
            isAdded = !payload.Seeds.ContainsKey(id);
            if (isAdded)
            {
                payload.Seeds[id] = (byte[])seed.Clone();
                payload.LatestSeed = id;
            }

            ZeroingOperations.ZeroMemory(seed);
        }
        while (!isAdded);
    }
}
