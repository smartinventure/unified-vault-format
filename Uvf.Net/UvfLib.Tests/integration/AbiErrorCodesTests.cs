using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Master.Exports;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Tests.integration
{
    /// <summary>Which code of the C ABI an exception of the library becomes, also when it arrives wrapped.</summary>
    [TestClass]
    public class AbiErrorCodesTests
    {
        public static IEnumerable<object[]> Cases => new[]
        {
            new object[] { new VaultFileRolledBackException(), TITAN_VAULT_ERROR_VAULT_ROLLED_BACK },
            new object[] { new VaultFileChangedException(), TITAN_VAULT_ERROR_VAULT_FILE_CHANGED },
            new object[] { new VaultFileMissingException(new[] { "a" }, Array.Empty<string>()), TITAN_VAULT_ERROR_VAULT_FILE_MISSING },
            new object[] { new RecoveryKeyOutdatedException(), TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED },
            new object[] { new InvalidCredentialException("wrong"), TITAN_VAULT_ERROR_INVALID_PASSWORD },
            new object[] { new DirectoryNotEmptyException("full"), TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY },
            new object[] { new InvalidVaultFileException("damaged"), TITAN_VAULT_ERROR_VAULT_CORRUPTED },
            new object[] { new DamagedFileException("damaged", new AuthenticationFailedException()), TITAN_VAULT_ERROR_VAULT_CORRUPTED },
            new object[] { new FileBusyException("busy"), TITAN_VAULT_ERROR_FILE_BUSY },
            new object[] { new VaultExistsException("vault.uvf"), TITAN_VAULT_ERROR_VAULT_EXISTS },
            new object[] { new FileNotFoundException(), TITAN_VAULT_ERROR_VAULT_NOT_FOUND },
            new object[] { new DirectoryNotFoundException(), TITAN_VAULT_ERROR_VAULT_NOT_FOUND },
            new object[] { new ArgumentException("bad"), TITAN_VAULT_ERROR_INVALID_PARAMETER },
            new object[] { new UnauthorizedAccessException(), TITAN_VAULT_ERROR_ACCESS_DENIED },
            new object[] { new IOException("disk"), TITAN_VAULT_ERROR_INTERNAL },
        };

        [DataTestMethod]
        [DynamicData(nameof(Cases))]
        public void Of_Exception_IsItsCode(Exception exception, int expected)
            => Assert.AreEqual(expected, AbiErrorCodes.Of(exception));

        [DataTestMethod]
        [DynamicData(nameof(Cases))]
        public void Of_WrappedInAggregateAndIOException_IsTheCodeOfTheInnerOne(Exception exception, int expected)
            => Assert.AreEqual(expected, AbiErrorCodes.Of(new AggregateException(new IOException("Failed to do it", exception))));

        [TestMethod]
        public void Of_SpecificInsideGeneric_SpecificWins()
            => Assert.AreEqual(
                TITAN_VAULT_ERROR_VAULT_FILE_CHANGED,
                AbiErrorCodes.Of(new FileNotFoundException("outer", new VaultFileChangedException())));

        [TestMethod]
        public void OfRecovery_MistypedOrOtherVault_IsInvalidRecoveryKey()
        {
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY, AbiErrorCodes.OfRecovery(new FormatException("word")));
            Assert.AreEqual(TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY, AbiErrorCodes.OfRecovery(new InvalidOperationException("other vault")));
            Assert.AreEqual(TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED, AbiErrorCodes.OfRecovery(new RecoveryKeyOutdatedException()));
        }

        [TestMethod]
        public void Codes_AreDistinct()
        {
            int[] codes =
            {
                TITAN_VAULT_ERROR_INVALID_PARAMETER, TITAN_VAULT_ERROR_VAULT_NOT_FOUND, TITAN_VAULT_ERROR_INVALID_PASSWORD,
                TITAN_VAULT_ERROR_ACCESS_DENIED, TITAN_VAULT_ERROR_VAULT_CORRUPTED, TITAN_VAULT_ERROR_INSUFFICIENT_BUFFER,
                TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT, TITAN_VAULT_ERROR_VAULT_ROLLED_BACK, TITAN_VAULT_ERROR_VAULT_FILE_CHANGED,
                TITAN_VAULT_ERROR_VAULT_FILE_MISSING, TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED, TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY,
                TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY, TITAN_VAULT_ERROR_FILE_BUSY, TITAN_VAULT_ERROR_VAULT_EXISTS, TITAN_VAULT_ERROR_INTERNAL,
            };

            CollectionAssert.AllItemsAreUnique(codes);
        }
    }
}
