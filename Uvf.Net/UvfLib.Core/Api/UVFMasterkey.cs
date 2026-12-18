// Unified Vault Format (UVF) for C# and other languages.
// Copyright (c) Smart In Venture 2025- https://www.speedbits.io
// Licensed under AGPL-3.0 (commercial licenses available); see LICENSE.

namespace UvfLib.Core.Api
{
    /// <summary>
    /// The master key of a Unified Vault Format vault: its seeds and the salt of the key derivation. The seeds themselves
    /// are not accessible.
    /// </summary>
    public interface UVFMasterkey : RevolvingMasterkey
    {
        /// <summary>The spec version of the vault, which is written to the header of every new file.</summary>
        int SpecVersion { get; }

        /// <summary>ID of the first seed, from which the root directory ID is derived.</summary>
        int InitialSeed { get; }

        /// <summary>ID of the seed for new files and directories.</summary>
        int LatestSeed { get; }
    }
}
