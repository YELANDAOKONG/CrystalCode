using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Something a checker verdict waits for.</summary>
public sealed class PursueWaitEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public int CheckPosition { get; set; }

    public int Position { get; set; }

    public string Text { get; set; } = string.Empty;
}
