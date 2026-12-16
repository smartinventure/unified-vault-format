using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Tests.Uvf.UvfStreamFixture;

namespace UvfLib.Tests.Uvf;

/// <summary>A writable handle that did not change a file leaves alone what another handle made of it.</summary>
[TestClass]
public class UvfTwoHandlesTests
{
    private static UvfStreamFixture s_fixture = null!;

    [ClassInitialize]
    public static void Setup(TestContext context) => s_fixture = new UvfStreamFixture();

    [ClassCleanup]
    public static void Cleanup() => s_fixture.Dispose();

    [TestMethod]
    [DataRow(0)]
    [DataRow(10)]
    [DataRow(Block)]
    [DataRow(2 * Block)]
    public void FlushAndDispose_OtherHandleAppended_KeepTheAppendedData(int length)
    {
        byte[] expected = Data(length + 100_000);
        var file = new SharedFile(s_fixture.Encrypt(expected[..length]));
        Stream idle = s_fixture.OpenWriter(file.Open(), randomWrite: true);

        Append(file, expected, length);
        idle.Flush();
        CollectionAssert.AreEqual(expected, s_fixture.Decrypt(file.ToArray()), "after Flush");
        idle.Dispose();

        CollectionAssert.AreEqual(expected, s_fixture.Decrypt(file.ToArray()), "after Dispose");
    }

    [TestMethod]
    [DataRow(100)]
    [DataRow(Block)]
    [DataRow(0)]
    public void FlushAndDispose_OtherHandleShrank_LeaveTheShortFile(int newLength)
    {
        byte[] cleartext = Data(2 * Block);
        var file = new SharedFile(s_fixture.Encrypt(cleartext));
        Stream idle = s_fixture.OpenWriter(file.Open(), randomWrite: true);

        using (Stream other = s_fixture.OpenWriter(file.Open(), randomWrite: true))
        {
            other.SetLength(newLength);
        }

        idle.Flush();
        idle.Dispose();

        CollectionAssert.AreEqual(cleartext[..newLength], s_fixture.Decrypt(file.ToArray()));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(10)]
    [DataRow(Block)]
    public void Write_OtherHandleAppendedSinceOpen_ChangesOnlyTheWrittenBytes(int length)
    {
        byte[] expected = Data(length + 100_000);
        var file = new SharedFile(s_fixture.Encrypt(expected[..length]));
        Stream first = s_fixture.OpenWriter(file.Open(), randomWrite: true);

        Append(file, expected, length);
        first.Write(new byte[] { 1, 2, 3 });
        first.Dispose();

        new byte[] { 1, 2, 3 }.CopyTo(expected, 0);
        CollectionAssert.AreEqual(expected, s_fixture.Decrypt(file.ToArray()));
    }

    private static void Append(SharedFile file, byte[] cleartext, int from)
    {
        using Stream other = s_fixture.OpenWriter(file.Open(), randomWrite: true);
        other.Position = from;
        other.Write(cleartext, from, cleartext.Length - from);
    }
}
