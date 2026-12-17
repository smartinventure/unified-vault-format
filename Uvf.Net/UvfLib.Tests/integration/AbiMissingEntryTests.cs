using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Every export that needs an existing entry reports one that is missing as TITAN_VAULT_ERROR_VAULT_NOT_FOUND.</summary>
    [TestClass]
    public class AbiMissingEntryTests : AbiEntryVaultFolder
    {
        private const string Missing = "/missing";
        private const string InMissingDirectory = "/missing-directory/file";

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void FileInfo_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.FileInfo(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void FileInfo_InMissingDirectory_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.FileInfo(vault, InMissingDirectory));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenRead_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.OpenRead(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void OpenWithFlags_MissingWithoutCreate_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.OpenWithFlags(vault, Missing, TITAN_VAULT_O_RDWR | TITAN_VAULT_O_TRUNC));


        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ReadFile_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.ReadFile(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ReadFile_Missing_SetsTheSizeToZero(TestVaultFormat format)
            => WithVault(format, vault =>
                Assert.AreEqual((TITAN_VAULT_ERROR_VAULT_NOT_FOUND, 0), AbiEntryCalls.ReadFileOnce(vault, Missing, 123)));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ReadFile_NoPath_SetsTheSizeToZero(TestVaultFormat format)
            => WithVault(format, vault =>
                Assert.AreEqual((TITAN_VAULT_ERROR_INVALID_PARAMETER, 0), AbiEntryCalls.ReadFileOnce(vault, null, 123)));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ReadAllText_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.ReadAllText(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void DeleteFile_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.DeleteFile(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void DeleteDirectory_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.DeleteDirectory(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void DeleteEmptyDirectory_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiQueries.DeleteEmptyDirectory(vault, Missing));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Move_MissingSource_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiEntryCalls.Move(vault, Missing, "/elsewhere"));

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Move_IntoMissingDirectory_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault =>
            {
                Assert.AreEqual(TITAN_VAULT_SUCCESS, AbiEntryCalls.WriteAllText(vault, "/file", "content"));
                return AbiEntryCalls.Move(vault, "/file", InMissingDirectory);
            });

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void ListDirectory_Missing_IsNotFound(TestVaultFormat format)
            => AssertNotFound(format, vault => AbiQueries.ListDirectory(vault, Missing, 4).Code);

        [DataTestMethod]
        [DynamicData(nameof(Formats), typeof(AbiEntryVaultFolder))]
        public void Exists_Missing_IsNo(TestVaultFormat format)
            => WithVault(format, vault =>
            {
                Assert.AreEqual(0, AbiEntryCalls.FileExists(vault, Missing));
                Assert.AreEqual(0, AbiEntryCalls.DirectoryExists(vault, Missing));
            });

        private void AssertNotFound(TestVaultFormat format, Func<IntPtr, int> call)
            => WithVault(format, vault =>
            {
                int code = call(vault);
                Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, code, $"code {code}, last error code {AbiCalls.LastErrorCode()}");
                Assert.AreEqual(TITAN_VAULT_ERROR_VAULT_NOT_FOUND, AbiCalls.LastErrorCode(), "the last error code");
            });
    }
}
