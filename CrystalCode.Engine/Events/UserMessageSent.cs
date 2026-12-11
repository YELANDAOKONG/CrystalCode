using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Events;

/// <summary>
/// A user message was accepted and the turn is about to start.
/// Text may contain trusted image markers; see <c>AttachmentMarkerText</c>.
/// </summary>
public sealed record UserMessageSent(string Text) : SessionEvent
{
    /// <summary>The ordered parts of the message, when available.</summary>
    public SessionContent? Content { get; init; }
}
