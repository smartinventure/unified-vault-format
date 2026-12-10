namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Whether disposing a stream over an underlying storage handle also closes that handle.
    /// </summary>
    internal enum StorageHandleOwnership
    {
        LeaveOpen,
        CloseWithStream,
    }
}
