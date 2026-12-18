using System;
using System.Security.Cryptography;
using UvfLib.Core.Api;

namespace UvfLib.Core.V3
{
    /// <summary>
    /// Implementation of the CryptoFactory interface for v3 format.
    /// </summary>
    public sealed class CryptoFactoryImpl : CryptoFactory
    {
        private readonly UVFMasterkey _masterkey;
        private readonly RandomNumberGenerator _random;

        /// <summary>
        /// Creates a new crypto factory.
        /// </summary>
        /// <param name="revolvingMasterkey">The revolving masterkey</param>
        public CryptoFactoryImpl(UVFMasterkey masterkey)
        {
            _masterkey = masterkey ?? throw new ArgumentNullException(nameof(masterkey));
            _random = RandomNumberGenerator.Create();
        }

        /// <summary>
        /// Creates a cryptor instance.
        /// </summary>
        /// <returns>A new cryptor</returns>
        public Cryptor Create()
        {
            return new CryptorImpl(_masterkey, _random);
        }

        /// <summary>
        /// Creates a file name cryptor.
        /// </summary>
        /// <returns>A file name cryptor</returns>
        public FileNameCryptor CreateFileNameCryptor()
        {
            return new FileNameCryptorImpl(_masterkey, _random);
        }

        /// <summary>
        /// Creates a file content cryptor.
        /// </summary>
        /// <returns>A file content cryptor</returns>
        public IFileContentCryptor CreateFileContentCryptor()
        {
            return new FileContentCryptorImpl(_masterkey, _random);
        }

        /// <summary>
        /// Disposes of resources.
        /// </summary>
        public void Dispose()
        {
            _random.Dispose();

            // If masterkey is disposable, dispose it
            if (_masterkey is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
