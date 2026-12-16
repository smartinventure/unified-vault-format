namespace UvfLib.Core.Uvf;

/// <summary>
/// What an encrypted object belongs to. Each type has its own header key, so that an object of one type
/// cannot be presented as another (spec: file-content-encryption/README.md, "General requirements").
/// </summary>
public enum UvfNodeType
{
    /// <summary>The content of a regular file.</summary>
    File,

    /// <summary>Directory metadata, dir.uvf.</summary>
    Directory,

    /// <summary>Symlink metadata, symlink.uvf.</summary>
    Symlink,
}
