namespace CrystalCode.Engine.Events;

/// <summary>Remote attachment slots reused and prepared for the latest outbound attempt.</summary>
public sealed record AttachmentUploadsChanged(int Reused, int Total) : SessionEvent;
