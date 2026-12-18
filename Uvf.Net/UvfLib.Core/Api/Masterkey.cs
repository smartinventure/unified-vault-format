// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

using System;

namespace UvfLib.Core.Api
{
    /// <summary>
    /// Represents a master key, providing access to raw key material and destroy capability.
    /// (Original structure before refactoring attempt)
    /// </summary>
    public interface Masterkey : IDisposable
    {
        /// <summary>
        /// Securely destroys the key material.
        /// </summary>
        void Destroy();

        /// <summary>
        /// Checks if the key has been destroyed.
        /// </summary>
        /// <returns>True if the key has been destroyed, false otherwise</returns>
        bool IsDestroyed(); // Method, not property
    }
}
