using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Common;
using UvfLib.Core.Jwe;
using UvfLib.Core.Uvf;
using static UvfLib.Tests.Uvf.VaultFiles;

namespace UvfLib.Tests.Uvf;

/// <summary>New seeds whose ID is already taken.</summary>
[TestClass]
public class SeedRotationTests
{
    [TestMethod]
    public void RotateSeed_IdCollision_DrawsAgain()
    {
        byte[] seed = RandomNumberGenerator.GetBytes(32);
        byte[] other = RandomNumberGenerator.GetBytes(32);
        var draws = new Queue<byte[]>(new[] { seed, seed, other });
        using UvfVaultFile vault = Create(Settings with { DrawSeed = () => (byte[])draws.Dequeue().Clone() });
        string initial = vault.Payload.InitialSeed;
        vault.Save();

        vault.RotateSeed();
        vault.Save();

        Assert.AreEqual(0, draws.Count);
        Assert.AreEqual(2, vault.Payload.Seeds.Count);
        Assert.AreEqual(initial, vault.Payload.InitialSeed);
        CollectionAssert.AreEqual(other, vault.Payload.Seeds[vault.Payload.LatestSeed]);
    }

    // Another seed with the same ID must not replace the existing one. Such a pair is found by trying 2^16 seeds or so.
    [TestMethod]
    public void RotateSeed_OtherSeedWithSameId_KeepsExistingSeed()
    {
        var draws = new Queue<byte[]>();
        using UvfVaultFile vault = Create(Settings with
        {
            DrawSeed = () => draws.Count > 0 ? draws.Dequeue() : RandomNumberGenerator.GetBytes(32),
        });
        (byte[] First, byte[] Second) pair = FindCollision(Base64Url.Decode(vault.Payload.KdfSalt));
        vault.Save();

        draws.Enqueue((byte[])pair.First.Clone());
        vault.RotateSeed();
        vault.Save();
        draws.Enqueue((byte[])pair.Second.Clone());
        vault.RotateSeed();
        byte[] saved = vault.Save();

        using UvfVaultFile read = Open(saved);
        Assert.AreEqual(3, read.Payload.Seeds.Count);
        CollectionAssert.Contains(SeedTexts(read.Payload).Values, Base64Url.Encode(pair.First));
        CollectionAssert.DoesNotContain(SeedTexts(read.Payload).Values, Base64Url.Encode(pair.Second));
    }

    private static (byte[] First, byte[] Second) FindCollision(byte[] kdfSalt)
    {
        var seen = new Dictionary<int, byte[]>();
        while (true)
        {
            byte[] seed = RandomNumberGenerator.GetBytes(32);
            int id = SeedId.FromDigest(SeedId.Digest(seed, kdfSalt));
            if (!seen.TryAdd(id, seed))
            {
                return (seen[id], seed);
            }
        }
    }
}
