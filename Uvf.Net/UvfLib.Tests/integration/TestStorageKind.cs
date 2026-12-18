namespace UvfLib.Tests.integration
{
    /// <summary>How the storage below a vault hands out open files.</summary>
    public enum TestStorageKind
    {
        /// <summary>A handle gives the vault a stream.</summary>
        Local,

        /// <summary>A handle is only a number.</summary>
        Numbered,
    }
}
