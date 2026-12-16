namespace UvfLib.Master.Decorators
{
    /// <summary>A file that was opened on the storage below a vault.</summary>
    /// <param name="Handle">The storage's handle.</param>
    /// <param name="Stream">A stream over the handle.</param>
    internal readonly record struct OpenedFile(IntPtr Handle, Stream Stream);
}
