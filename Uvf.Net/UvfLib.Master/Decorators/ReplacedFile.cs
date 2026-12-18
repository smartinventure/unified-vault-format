namespace UvfLib.Master.Decorators
{
    /// <summary>What the file at the destination of a move looked like before. No two files have the same header.</summary>
    /// <param name="OwnHeader">The header of the file that is to be replaced; shorter if the file has none yet.</param>
    /// <param name="IsLikeSource">Whether the file that takes its place has no header yet either, so that both look the same.</param>
    internal sealed record ReplacedFile(byte[] OwnHeader, bool IsLikeSource);
}
