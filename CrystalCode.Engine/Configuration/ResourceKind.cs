namespace CrystalCode.Engine.Configuration;

/// <summary>
/// The input a resource description model describes for a session model that
/// cannot read it. <see cref="Image"/>, <see cref="Audio"/>, and <see cref="Video"/> are connected; documents are
/// configuration only.
/// </summary>
public enum ResourceKind
{
    Image,
    Audio,
    Video,
    Document
}
