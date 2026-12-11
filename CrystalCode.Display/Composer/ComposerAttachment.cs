namespace CrystalCode.Display.Composer;

/// <summary>An attachment and its insertion position in the composer text.</summary>
public sealed record ComposerAttachment(int Offset, string Kind, int Number)
{
    public string Label => $"[{Kind} #{Number}]";
}
