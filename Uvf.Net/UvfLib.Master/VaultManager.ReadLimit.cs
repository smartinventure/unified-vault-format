// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using UvfLib.Master.Decorators;

namespace UvfLib.Master
{
    public partial class VaultManager
    {
        /// <summary>
        /// Limits how long one read of an encrypted file in the storage may take; null (the default) for no limit. A read
        /// that takes longer fails with an <see cref="IOException"/>, and the file's later reads fail at once until the
        /// vault is opened again; other files are not affected. For storages that can block a read for good, such as a
        /// network mount whose server lost the file.
        /// </summary>
        /// <exception cref="InvalidOperationException">No vault is open.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The limit is zero or negative.</exception>
        public void SetBackingReadTimeout(TimeSpan? timeout)
        {
            if (_vaultStorage is not CryptorStorageDecoratorBase storage)
            {
                throw new InvalidOperationException("No vault is open.");
            }

            storage.BackingReadTimeout = timeout;
        }
    }
}
