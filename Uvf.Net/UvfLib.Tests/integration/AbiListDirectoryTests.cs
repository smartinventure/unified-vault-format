using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>titan_vault_list_directory reports the number of entries and never cuts the list without saying so.</summary>
    [TestClass]
    public class AbiListDirectoryTests : AbiVaultFolder
    {
        private static readonly string[] Names = { "a", "b", "c" };

        [TestMethod]
        public void ListDirectory_CapacityTooSmall_ReturnsInsufficientBufferWithTotal()
        {
            WithThreeEntries(vault =>
            {
                (int code, int max, string?[] names) = AbiQueries.ListDirectory(vault, "/", 2);

                Assert.AreEqual(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, code);
                Assert.AreEqual(3, max);
                Assert.AreEqual(0, names.Length, "nothing may be allocated");
            });
        }

        [TestMethod]
        public void ListDirectory_NullBuffer_ReturnsInsufficientBufferWithTotal()
        {
            WithThreeEntries(vault =>
            {
                (int code, int max, _) = AbiQueries.ListDirectory(vault, "/", 0, nullBuffer: true);

                Assert.AreEqual(TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER, code);
                Assert.AreEqual(3, max);
            });
        }

        [TestMethod]
        public void ListDirectory_ExactCapacity_ReturnsAllEntriesAndTotal()
        {
            WithThreeEntries(vault =>
            {
                (int code, int max, string?[] names) = AbiQueries.ListDirectory(vault, "/", 3);

                Assert.AreEqual(3, code);
                Assert.AreEqual(3, max);
                CollectionAssert.AreEquivalent(Names, names);
            });
        }

        [TestMethod]
        public void ListDirectory_EmptyDirectoryWithNullBuffer_ReturnsZero()
        {
            IntPtr vault = CreateAndLoad();
            try
            {
                (int code, int max, _) = AbiQueries.ListDirectory(vault, "/", 0, nullBuffer: true);

                Assert.AreEqual(0, code);
                Assert.AreEqual(0, max);
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }
        }

        private void WithThreeEntries(Action<IntPtr> test)
        {
            PinsOfNewVault();
            using (var manager = Master.VaultManager.LoadUvfVaultAsync(VaultPath, AdminPassword.ToCharArray()).Result)
            {
                foreach (string name in Names)
                {
                    manager.WriteAllTextAsync("/" + name, name).Wait();
                }
            }

            IntPtr vault = AbiCalls.LoadUvfVault(VaultPath, AdminPassword, null, null);
            try
            {
                test(vault);
            }
            finally
            {
                AbiCalls.CloseVault(vault);
            }
        }
    }
}
