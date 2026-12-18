using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>File content for tests.</summary>
    internal static class TestContent
    {
        public static byte[] Filled(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

        public static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

        public static void AssertContent(byte[] expected, byte[] actual)
        {
            Assert.AreEqual(expected.Length, actual.Length, "length");
            int difference = expected.AsSpan().CommonPrefixLength(actual);
            Assert.AreEqual(expected.Length, difference, "first wrong byte");
        }
    }
}
