using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// titan_vault_open_stream_with_flags on an existing file, in both formats: O_TRUNC empties it, a write without
    /// O_TRUNC keeps the rest of the content, O_APPEND writes at the end, and the file never stays open.
    /// </summary>
    [TestClass]
    public class AbiOpenWithFlagsTests : AbiEntryVaultFolder
    {
        private const string File = "/file";
        private const string Content = "some content";

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_WriteOnlyTruncate_EmptiesTheFile(TestVaultFormat format)
            => AssertEmptied(format, TITAN_VAULT_O_WRONLY | TITAN_VAULT_O_TRUNC);

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_ReadWriteTruncate_EmptiesTheFile(TestVaultFormat format)
            => AssertEmptied(format, TITAN_VAULT_O_RDWR | TITAN_VAULT_O_TRUNC);

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_ReadWrite_OverwritesInPlace(TestVaultFormat format)
            => AssertWritten(format, TITAN_VAULT_O_RDWR, "S", "Some content");

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_WriteOnly_KeepsTheRest(TestVaultFormat format)
            => AssertWritten(format, TITAN_VAULT_O_WRONLY, "S", "Some content");

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_WriteOnlyAppend_WritesAtTheEnd(TestVaultFormat format)
            => AssertWritten(format, TITAN_VAULT_O_WRONLY | TITAN_VAULT_O_APPEND, "!", "some content!");

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_ReadWriteTruncate_WritesTheNewContent(TestVaultFormat format)
            => AssertWritten(format, TITAN_VAULT_O_RDWR | TITAN_VAULT_O_TRUNC, "new", "new");

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_ReadOnlyTruncate_IsInvalidAndKeepsTheFile(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, File, System.Text.Encoding.UTF8.GetBytes(Content)));

                Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_PARAMETER, AbiEntryCalls.OpenWithFlags(vault, File, TITAN_VAULT_O_RDONLY | TITAN_VAULT_O_TRUNC));

                Assert.AreEqual(Content, AbiEntryCalls.Text(vault, File));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.DeleteFile(vault, File), "the file must not stay open");
            });

        private void AssertEmptied(TestVaultFormat format, int flags)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteAllText(vault, File, Content));

                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.OpenWithFlags(vault, File, flags), $"last error {AbiCalls.LastErrorCode()}: {AbiCalls.LastError()}");

                Assert.AreEqual((TITAN_VAULT_SUCCESS, 0L), AbiEntryCalls.FileSize(vault, File));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.ReadToEnd(vault, File));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.DeleteFile(vault, File), "the file must not stay open");
            });

        private void AssertWritten(TestVaultFormat format, int flags, string written, string expected)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteFile(vault, File, System.Text.Encoding.UTF8.GetBytes(Content)));

                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteWithFlags(vault, File, flags, written), $"last error {AbiCalls.LastErrorCode()}: {AbiCalls.LastError()}");

                Assert.AreEqual(expected, AbiEntryCalls.Text(vault, File));
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.DeleteFile(vault, File), "the file must not stay open");
            });
    }
}
