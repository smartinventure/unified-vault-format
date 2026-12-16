using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>
/// Random writes, length changes and flushes of one stream on a disk that is sometimes full or cannot cut files,
/// compared with a plain array. The seeds are fixed, so a failure can be repeated.
/// </summary>
[TestClass]
public class UvfRandomWriteFuzzTests
{
    private const int Seeds = 50;
    private const int Steps = 25;
    private const int SmallFileBlocks = 5;
    private const int LargeFileBlocks = 80; // more than the stream keeps in memory

    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    public void RandomSteps_SomeFail_FileStaysValidAndKeepsItsContent()
    {
        for (int seed = 0; seed < Seeds; seed++)
        {
            RunSeed(seed);
        }
    }

    private static void RunSeed(int seed)
    {
        var random = new Random(seed);
        var disk = new FullDiskStream();
        Stream writer = s_fixture.OpenWriter(disk, randomWrite: true);
        byte[] content = [];
        for (int step = 0; step < Steps; step++)
        {
            string context = $"seed {seed}, step {step}";
            int kind = random.Next(6);
            bool isFull = random.Next(4) == 0;
            disk.DiskSize = isFull ? Math.Max(disk.Length, random.Next(1, 90) * (long)BlockOnDisk / 2) : long.MaxValue;
            disk.CanBeCut = kind != 3 || isFull || random.Next(3) != 0;
            int maxLength = (random.Next(5) == 0 ? LargeFileBlocks : SmallFileBlocks) * Block;

            content = kind switch
            {
                <= 2 => Write(writer, disk, content, NextPosition(random, maxLength), NextData(random, maxLength), context),
                3 => SetLength(writer, content, NextPosition(random, maxLength)),
                _ => Flush(writer, content),
            };

            s_fixture.Decrypt(disk.ToArray()); // throws if the file is not complete
            Assert.AreEqual(content.Length, writer.Length, context);
        }

        Repair(disk);
        writer.Dispose();
        Assert.IsTrue(s_fixture.Decrypt(disk.ToArray()).AsSpan().SequenceEqual(content), $"seed {seed}: the content differs");
    }

    /// <summary>After a failed write, each byte is the old or the new one, and nothing that was there is missing.</summary>
    private static byte[] Write(Stream writer, FullDiskStream disk, byte[] before, int position, byte[] data, string context)
    {
        byte[] after = new byte[Math.Max(before.Length, position + data.Length)];
        before.CopyTo(after, 0);
        data.CopyTo(after, position);
        try
        {
            writer.Position = position;
            writer.Write(data);
            return after;
        }
        catch (IOException)
        {
            s_fixture.Decrypt(disk.ToArray());
            Repair(disk);
            byte[] now = new byte[writer.Length];
            writer.Position = 0;
            writer.ReadExactly(now);
            Assert.IsTrue(now.Length >= before.Length, $"{context}: the file became shorter");
            for (int i = 0; i < now.Length; i++)
            {
                if (now[i] != after[i] && (i >= before.Length || now[i] != before[i]))
                {
                    Assert.Fail($"{context}: byte {i} is neither the old nor the new one");
                }
            }

            return now;
        }
    }

    private static byte[] SetLength(Stream writer, byte[] content, int length)
    {
        try
        {
            writer.SetLength(length);
            Array.Resize(ref content, length);
        }
        catch (IOException)
        {
            // nothing has changed
        }

        return content;
    }

    private static byte[] Flush(Stream writer, byte[] content)
    {
        try
        {
            writer.Flush();
        }
        catch (IOException)
        {
            // what could not be written stays in memory
        }

        return content;
    }

    private static void Repair(FullDiskStream disk)
    {
        disk.DiskSize = long.MaxValue;
        disk.CanBeCut = true;
    }

    /// <summary>Half of the positions are at or right next to the start of a block.</summary>
    private static int NextPosition(Random random, int maximum) => random.Next(2) == 0
        ? Math.Max(0, random.Next(maximum / Block + 1) * Block + random.Next(-1, 2))
        : random.Next(maximum);

    private static byte[] NextData(Random random, int maxLength)
    {
        byte[] data = new byte[Math.Max(1, NextPosition(random, maxLength))];
        random.NextBytes(data);
        return data;
    }
}
