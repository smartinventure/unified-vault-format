namespace UvfLib.Master.Decorators
{
    /// <summary>What a file of the vault is opened for.</summary>
    internal enum VaultFileUse
    {
        /// <summary>For the handle API: the first call decides about the stream.</summary>
        OnDemand,

        /// <summary>For a stream that reads.</summary>
        Read,

        /// <summary>For a stream that writes the whole content anew, from start to end.</summary>
        WriteSequential,

        /// <summary>For a stream that reads and writes anywhere.</summary>
        WriteRandom,
    }
}
