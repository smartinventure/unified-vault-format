using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>titan_vault_move of a directory onto one that is not empty is TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY.</summary>
    [TestClass]
    public class AbiDirectoryMoveTests : AbiEntryVaultFolder
    {
        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Move_DirectoryOntoNonEmptyDirectory_IsDirectoryNotEmpty(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/source"));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/destination"));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteAllText(vault, "/destination/keep", "content"));

                int code = AbiEntryCalls.Move(vault, "/source", "/destination");

                Assert.AreEqual(TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY, code, $"last error code {AbiCalls.LastErrorCode()}");
                Assert.AreEqual(TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY, AbiCalls.LastErrorCode());
                Assert.AreEqual(1, AbiEntryCalls.DirectoryExists(vault, "/source"));
                Assert.AreEqual(1, AbiEntryCalls.FileExists(vault, "/destination/keep"));
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Move_DirectoryOntoEmptyDirectory_ReplacesIt(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/source"));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.CreateDirectory(vault, "/destination"));

                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.Move(vault, "/source", "/destination"));
                Assert.AreEqual(0, AbiEntryCalls.DirectoryExists(vault, "/source"));
            });
    }
}
