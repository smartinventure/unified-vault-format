namespace UvfLib.Master.Decorators
{
    /// <summary>A place in the storage where a file is opened or created.</summary>
    /// <param name="path">The path in the storage.</param>
    /// <param name="reservation">Is disposed with this object; keeps other changes away until then.</param>
    internal sealed class StoredFileTarget(string path, IDisposable? reservation = null) : IDisposable
    {
        public string Path => path;

        public void Dispose() => reservation?.Dispose();
    }
}
