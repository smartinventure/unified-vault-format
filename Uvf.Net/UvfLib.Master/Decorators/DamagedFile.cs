using System.Security.Cryptography;
using UvfLib.Core.Api;

namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Tells the errors of decrypting a file of the vault that mean its ciphertext is damaged, so that callers get one
    /// <see cref="DamagedFileException"/> for them in both formats. An error of the storage, and a fault of the platform's
    /// cryptography, is never one of them.
    /// </summary>
    internal static class DamagedFile
    {
        /// <summary>
        /// Whether opening, reading or changing a file failed because its ciphertext is damaged: a header or block whose
        /// authentication tag does not match, or a structure no intact file has (a header that does not start like one,
        /// a file that ends inside a block).
        /// </summary>
        public static bool IsDamage(Exception exception)
            => exception is InvalidCiphertextException or AuthenticationFailedException or AuthenticationTagMismatchException;

        public static DamagedFileException From(Exception exception)
            => new($"The file is damaged: {exception.Message}", exception);
    }
}
