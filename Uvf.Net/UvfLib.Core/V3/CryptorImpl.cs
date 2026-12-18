using System;
using System.Security.Cryptography;
using UvfLib.Core.Api;
using UvfLib.Core.Uvf;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the Cryptor interface for v3 format.
    /// </summary>
    public sealed class CryptorImpl : ICryptor
    {
        private readonly UVFMasterkey _masterkey;
        private readonly FileContentCryptorImpl _fileContentCryptor;
        private readonly RandomNumberGenerator _random;

        /// <summary>
        /// Package-private constructor.
        /// Use CryptoFactory to obtain a Cryptor instance.
        /// </summary>
        /// <param name="masterkey">The masterkey</param>
        /// <param name="random">The random number generator</param>
        public CryptorImpl(UVFMasterkey masterkey, RandomNumberGenerator random)
        {
            _masterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _fileContentCryptor = new FileContentCryptorImpl(_masterkey, _random);
        }

        /// <inheritdoc/>
        public IFileContentCryptor FileContentCryptor()
        {
            AssertNotDestroyed();
            return _fileContentCryptor;
        }

        /// <inheritdoc/>
        public FileHeaderCryptor FileHeaderCryptor()
        {
            return FileHeaderCryptor(UvfNodeType.File);
        }

        /// <inheritdoc/>
        public FileHeaderCryptor FileHeaderCryptor(int revision)
        {
            return FileHeaderCryptor(UvfNodeType.File, revision);
        }

        /// <summary>The header cryptor for objects of one node type.</summary>
        /// <param name="nodeType">What the headers belong to; selects the header key.</param>
        /// <param name="seedId">The seed that new headers refer to; the latest one if null. Reading uses the seed in the header.</param>
        public FileHeaderCryptor FileHeaderCryptor(UvfNodeType nodeType, int? seedId = null)
        {
            AssertNotDestroyed();
            return new FileHeaderCryptorImpl(_masterkey, _random, seedId ?? _masterkey.GetCurrentRevision(), _masterkey.SpecVersion, nodeType);
        }

        /// <inheritdoc/>
        public FileNameCryptor FileNameCryptor()
        {
            throw new NotSupportedException(
                "A UVF name cryptor needs the seed of its directory. Use FileNameCryptor(int revision), or " +
                "DirectoryContentCryptor().FileNameEncryptor(directoryMetadata) and FileNameDecryptor(directoryMetadata).");
        }

        /// <inheritdoc/>
        public FileNameCryptor FileNameCryptor(int revision)
        {
            AssertNotDestroyed();
            if (!_masterkey.HasRevision(revision))
            {
                throw new ArgumentException($"Masterkey does not have revision {revision}", nameof(revision));
            }
            return new FileNameCryptorImpl(_masterkey, _random, revision);
        }

        /// <inheritdoc/>
        public DirectoryContentCryptor DirectoryContentCryptor()
        {
            AssertNotDestroyed();
            return new DirectoryContentCryptorImpl(_masterkey, _random, this);
        }

        /// <inheritdoc/>
        public bool IsDestroyed()
        {
            return _masterkey.IsDestroyed();
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Destroy();
        }

        /// <inheritdoc/>
        public void Destroy()
        {
            _masterkey.Destroy();
        }

        private void AssertNotDestroyed()
        {
            if (IsDestroyed())
            {
                throw new InvalidOperationException("Cryptor destroyed.");
            }
        }
    }
}
