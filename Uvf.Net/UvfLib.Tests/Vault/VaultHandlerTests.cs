using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UvfLib.Vault;

namespace UvfLib.Tests.Vault
{
    [TestClass]
    public class VaultHandlerTests
    {
        private const long HeaderSize = 68;
        private const long ChunkOverhead = 28;
        private const long ChunkSize = 32768;
        private const long UvfChunkSize = 32740;

        private static string s_directory = null!;
        private static VaultHandler s_cryptomator = null!;
        private static VaultHandler s_uvf = null!;

        [ClassInitialize]
        public static void Setup(TestContext context)
        {
            s_directory = Path.Combine(Path.GetTempPath(), $"VaultHandlerTests-{Guid.NewGuid():N}");
            string uvfFile = Path.Combine(s_directory, "vault.uvf");
            byte[] password = Encoding.UTF8.GetBytes("size-pass-123");
            Directory.CreateDirectory(s_directory);
            VaultHandler.CreateNewCryptomatorV8VaultComplete(s_directory, password);
            s_cryptomator = VaultHandler.LoadCryptomatorV8Vault(File.ReadAllBytes(Path.Combine(s_directory, "masterkey.cryptomator")), password);
            VaultHandler.CreateNewUvfVault(uvfFile, password, encryptFilenames: true);
            s_uvf = VaultHandler.LoadUvfVault(File.ReadAllBytes(uvfFile), password);
        }

        [ClassCleanup]
        public static void Cleanup()
        {
            s_cryptomator.Dispose();
            s_uvf.Dispose();
            Directory.Delete(s_directory, recursive: true);
        }

        [TestMethod]
        [DataRow(0L, 0L)]
        [DataRow(HeaderSize, 0L)]
        [DataRow(HeaderSize + ChunkOverhead + 5, 5L)]
        [DataRow(HeaderSize + ChunkOverhead + ChunkSize, ChunkSize)]
        [DataRow(HeaderSize + ChunkOverhead + ChunkSize + ChunkOverhead + 1, ChunkSize + 1)]
        public void CalculateExpectedDecryptedSize_ValidSize_ReturnsCleartextSize(long encryptedSize, long expectedSize)
        {
            Assert.AreEqual(expectedSize, s_cryptomator.CalculateExpectedDecryptedSize(encryptedSize));
        }

        [TestMethod]
        [DataRow(1L)]
        [DataRow(HeaderSize - 1)]
        [DataRow(HeaderSize + ChunkOverhead - 1)]
        public void CalculateExpectedDecryptedSize_SizeBetweenZeroAndHeader_ThrowsArgumentException(long encryptedSize)
        {
            Assert.ThrowsException<ArgumentException>(() => s_cryptomator.CalculateExpectedDecryptedSize(encryptedSize));
        }

        [TestMethod]
        [DataRow(HeaderSize + ChunkOverhead, 0L)]
        [DataRow(HeaderSize + ChunkOverhead + 5, 5L)]
        [DataRow(HeaderSize + ChunkOverhead + UvfChunkSize + ChunkOverhead, UvfChunkSize)]
        [DataRow(HeaderSize + ChunkOverhead + UvfChunkSize + ChunkOverhead + 1, UvfChunkSize + 1)]
        [DataRow(0L, 0L)] // the rest are damaged files, which must stay listable
        [DataRow(1L, 0L)]
        [DataRow(HeaderSize, 0L)]
        [DataRow(HeaderSize + ChunkOverhead + UvfChunkSize, UvfChunkSize)]
        public void CalculateExpectedDecryptedSize_UvfSize_ReturnsCleartextSize(long encryptedSize, long expectedSize)
        {
            Assert.AreEqual(expectedSize, s_uvf.CalculateExpectedDecryptedSize(encryptedSize));
        }

        [TestMethod]
        [DataRow(0L, HeaderSize, HeaderSize + ChunkOverhead)]
        [DataRow(UvfChunkSize, HeaderSize + UvfChunkSize + ChunkOverhead, HeaderSize + UvfChunkSize + 2 * ChunkOverhead)]
        [DataRow(ChunkSize, HeaderSize + ChunkSize + ChunkOverhead, HeaderSize + ChunkSize + 2 * ChunkOverhead)]
        public void CalculateExpectedEncryptedSize_PerFormat_CountsItsBlocks(long size, long cryptomatorSize, long uvfSize)
        {
            Assert.AreEqual(cryptomatorSize, s_cryptomator.CalculateExpectedEncryptedSize(size));
            Assert.AreEqual(uvfSize, s_uvf.CalculateExpectedEncryptedSize(size));
        }
    }
}
