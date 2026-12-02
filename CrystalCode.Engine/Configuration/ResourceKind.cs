namespace CrystalCode.Engine.Configuration;

/// <summary>
/// The input a resource description model describes for a session model that
/// cannot read it. <see cref="Image"/> and <see cref="Video"/> are connected; audio and documents are
/// configuration only.
/// </summary>
public enum ResourceKind
{
    Image,
    Audio,
    Video,
    Document
}
