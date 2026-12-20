namespace CrystalCode.Engine.Events;

/// <summary>Replaces a foreground call's bounded tail, or removes it on completion.</summary>
public sealed record BashPreviewChanged(string Id, string Text, bool Finished) : SessionEvent;
