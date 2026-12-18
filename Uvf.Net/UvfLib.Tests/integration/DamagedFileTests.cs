using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Core.Api;
using UvfLib.Master.Decorators;

namespace UvfLib.Tests.integration
{
    /// <summary>
    /// Only ciphertext that fails authentication or has no valid structure counts as a damaged file. Errors of the storage
    /// and faults of the platform's cryptography do not.
    /// </summary>
    [TestClass]
    public class DamagedFileTests
    {
        [TestMethod]
        public void IsDamage_AuthenticationAndStructureFailures_AreDamage()
        {
            Assert.IsTrue(DamagedFile.IsDamage(new AuthenticationTagMismatchException()));
            Assert.IsTrue(DamagedFile.IsDamage(new AuthenticationFailedException("tag")));
            Assert.IsTrue(DamagedFile.IsDamage(new InvalidCiphertextException("structure")));
        }

        [TestMethod]
        public void IsDamage_PlatformCryptoFault_IsNotDamage()
            => Assert.IsFalse(DamagedFile.IsDamage(new CryptographicException("the crypto library could not be loaded")));

        [TestMethod]
        public void IsDamage_OtherErrors_AreNotDamage()
        {
            Assert.IsFalse(DamagedFile.IsDamage(new CryptoException("encryption failed")));
            Assert.IsFalse(DamagedFile.IsDamage(new ArgumentException("storage")));
            Assert.IsFalse(DamagedFile.IsDamage(new IOException("storage")));
        }
    }
}
