using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>titan_vault_read_all_text of an empty file returns an allocated empty string, not NULL, in both formats.</summary>
    [TestClass]
    public class AbiEmptyTextTests : AbiEntryVaultFolder
    {
        private const string EmptyFile = "/empty.txt";

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ReadAllText_EmptyFile_ReturnsEmptyString(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.OpenWrite(vault, EmptyFile));
                Assert.AreEqual(0L, AbiEntryCalls.FileSize(vault, EmptyFile).Size);

                string? text = AbiEntryCalls.Text(vault, EmptyFile);

                Assert.AreEqual(string.Empty, text);
            });
    }
}
