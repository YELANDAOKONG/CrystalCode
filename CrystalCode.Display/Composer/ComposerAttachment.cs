using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Composer;

/// <summary>An attachment and its insertion position in the composer text.</summary>
public sealed record ComposerAttachment(int Offset, string Kind, int Number)
{
    public string Label => $"[{Kind} #{Number}]";

    internal string Color => Kind switch
    {
        "Audio" => Theme.Custom,
        "Video" => Theme.Plan,
        "Document" => Theme.Accent,
        _ => Theme.Image
    };
}
