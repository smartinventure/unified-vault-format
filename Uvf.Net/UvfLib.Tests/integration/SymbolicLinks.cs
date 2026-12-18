using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UvfLib.Tests.integration
{
    /// <summary>Symbolic links that a test creates.</summary>
    internal static class SymbolicLinks
    {
        /// <summary>Skips the test where links can't be created.</summary>
        public static void Require()
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.Inconclusive("Creating symbolic links needs a privilege on Windows.");
            }
        }
    }
}
