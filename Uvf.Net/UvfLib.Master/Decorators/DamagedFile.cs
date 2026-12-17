using System.Security.Cryptography;
using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Tells the errors of decrypting a file of the vault that mean its ciphertext is damaged, so that callers get one
    /// <see cref="DamagedFileException"/> for them in both formats. An error of the storage is never one of them.
    /// </summary>
    internal static class DamagedFile
    {
        /// <summary>Whether reading or changing an opened file failed because its ciphertext is damaged.</summary>
        public static bool IsDamage(Exception exception) => exception is CryptoException or CryptographicException;

        /// <summary>
        /// Like <see cref="IsDamage"/>, while the file is opened. The UVF header parser throws an
        /// <see cref="ArgumentException"/> for a header that does not start like one, and the size of a Cryptomator file
        /// that no complete file has is one too.
        /// </summary>
        public static bool IsDamageWhileOpening(Exception exception) => IsDamage(exception) || exception is ArgumentException;

        public static DamagedFileException From(Exception exception)
            => new($"The file is damaged: {exception.Message}", exception);
    }
}
