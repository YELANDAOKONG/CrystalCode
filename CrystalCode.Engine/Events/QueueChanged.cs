using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Events;

/// <summary>
/// Follow-up messages waiting for the current turn, oldest first.
/// </summary>
public sealed record QueueChanged(IReadOnlyList<SessionContent> Content) : SessionEvent
{
    /// <summary>The terminal's text projection, including composer attachment markers.</summary>
    public IReadOnlyList<string> Items => Content.Select(content => content.ToLegacyText()).ToArray();
}
