// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using UvfLib.Core.Api;
using static UvfLib.Master.Exports.TitanVaultExports;

namespace UvfLib.Master.Exports
{
    /// <summary>
    /// Turns an exception of the library into a code of the C ABI. The library wraps exceptions (the storage decorators in
    /// <see cref="IOException"/>, synchronous waits in <see cref="AggregateException"/>), so the whole chain of inner
    /// exceptions is searched: a specific kind anywhere wins over a generic one.
    /// </summary>
    internal static class AbiErrorCodes
    {
        // Order matters: a subclass before its base class.
        private static readonly (Type Kind, int Code)[] Specific =
        {
            (typeof(VaultFileRolledBackException), TITAN_VAULT_ERROR_VAULT_ROLLED_BACK),
            (typeof(VaultFileChangedException), TITAN_VAULT_ERROR_VAULT_FILE_CHANGED),
            (typeof(VaultFileMissingException), TITAN_VAULT_ERROR_VAULT_FILE_MISSING),
            (typeof(RecoveryKeyOutdatedException), TITAN_VAULT_ERROR_RECOVERY_KEY_OUTDATED),
            (typeof(InvalidCredentialException), TITAN_VAULT_ERROR_INVALID_PASSWORD),
            (typeof(DirectoryNotEmptyException), TITAN_VAULT_ERROR_DIRECTORY_NOT_EMPTY),
            (typeof(InvalidVaultFileException), TITAN_VAULT_ERROR_VAULT_CORRUPTED),
            (typeof(DamagedFileException), TITAN_VAULT_ERROR_VAULT_CORRUPTED),
            (typeof(VaultExistsException), TITAN_VAULT_ERROR_VAULT_EXISTS),
            (typeof(FileBusyException), TITAN_VAULT_ERROR_FILE_BUSY),
            (typeof(UnsupportedVaultFormatException), TITAN_VAULT_ERROR_UNSUPPORTED_FORMAT),
        };

        private static readonly (Type Kind, int Code)[] Generic =
        {
            (typeof(FileNotFoundException), TITAN_VAULT_ERROR_VAULT_NOT_FOUND),
            (typeof(DirectoryNotFoundException), TITAN_VAULT_ERROR_VAULT_NOT_FOUND),
            (typeof(ArgumentException), TITAN_VAULT_ERROR_INVALID_PARAMETER),
            (typeof(UnauthorizedAccessException), TITAN_VAULT_ERROR_ACCESS_DENIED),
        };

        /// <summary>The code for an exception.</summary>
        public static int Of(Exception exception)
        {
            Exception[] chain = Chain(exception).ToArray();
            return Find(chain, Specific) ?? Find(chain, Generic) ?? TITAN_VAULT_ERROR_INTERNAL;
        }

        /// <summary>
        /// Like <see cref="Of"/>, for a recovery: a recovery key that is incomplete, has a wrong word or an old format
        /// (<see cref="FormatException"/>), or belongs to another vault (<see cref="InvalidOperationException"/>), is an
        /// invalid recovery key.
        /// </summary>
        public static int OfRecovery(Exception exception)
        {
            Exception[] chain = Chain(exception).ToArray();
            return Find(chain, Specific)
                ?? (chain.Any(link => link is FormatException or InvalidOperationException) ? TITAN_VAULT_ERROR_INVALID_RECOVERY_KEY : (int?)null)
                ?? Find(chain, Generic)
                ?? TITAN_VAULT_ERROR_INTERNAL;
        }

        /// <summary>The message of the first exception that is not only a wrapper of a synchronous wait.</summary>
        public static string MessageOf(Exception exception) => Chain(exception).First().Message;

        private static int? Find(Exception[] chain, (Type Kind, int Code)[] kinds)
        {
            foreach ((Type kind, int code) in kinds)
            {
                if (chain.Any(kind.IsInstanceOfType))
                {
                    return code;
                }
            }

            return null;
        }

        private static IEnumerable<Exception> Chain(Exception exception)
        {
            for (Exception? link = exception; link is not null; link = link.InnerException)
            {
                while (link is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                {
                    link = aggregate.InnerExceptions[0];
                }

                yield return link;
            }
        }
    }
}
