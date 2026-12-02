using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>The exact rendered entry a checker cited.</summary>
public sealed class PursueEvidenceEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public int CheckPosition { get; set; }

    public int Position { get; set; }

    public int Number { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;
}
