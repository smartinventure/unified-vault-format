namespace UvfLib.Master.Decorators
{
    /// <summary>What keeps changes of the directory structure of one vault apart.</summary>
    internal sealed class StructureLocks(StorageCallGuard guard)
    {
        /// <summary>One change at a time.</summary>
        public ChangeLock Changes { get; } = new(guard);

        /// <summary>Creating files, which does not wait for the changes, against removing their directory.</summary>
        public DirectoryGates Gates { get; } = new();

        /// <summary>Deleting the entries of a directory, which takes long, against moving or deleting it.</summary>
        public DeletionClaims Claims { get; } = new();
    }
}
