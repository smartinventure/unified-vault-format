namespace UvfLib.Master.Decorators
{
    /// <summary>The encrypted headers of two files before one replaces the other. No two files have the same one.</summary>
    /// <param name="OwnHeader">The header of the file that is to be replaced; shorter if the file has none yet.</param>
    /// <param name="NewHeader">The header of the file that takes its place.</param>
    internal sealed record ReplacedFile(byte[] OwnHeader, byte[] NewHeader);
}
