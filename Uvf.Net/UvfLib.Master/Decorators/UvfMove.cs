namespace UvfLib.Master.Decorators
{
    /// <summary>Where a move begins and ends.</summary>
    /// <param name="SourcePath">The path that the caller gave.</param>
    /// <param name="Source">Its place in the storage.</param>
    /// <param name="TargetPath">The path that the caller gave.</param>
    /// <param name="Target">Its place in the storage.</param>
    /// <param name="Passed">The content directories of the target's parents, which must stay.</param>
    internal sealed record UvfMove(string SourcePath, UvfNode Source, string TargetPath, UvfNode Target, ISet<string> Passed)
    {
        public bool HasSamePlaces(UvfMove other) =>
            Source.StoredPath == other.Source.StoredPath && Target.StoredPath == other.Target.StoredPath;
    }
}
