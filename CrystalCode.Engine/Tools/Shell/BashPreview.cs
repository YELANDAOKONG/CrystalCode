namespace CrystalCode.Engine.Tools.Shell;

/// <summary>Transient output tail for a running call or background task.</summary>
public sealed record BashPreview(string Id, bool Background, string Text)
{
    internal const int Capacity = 8192;
}
