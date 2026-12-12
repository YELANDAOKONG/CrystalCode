using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>A row distinguishes tracked sessions from sessions saved before reasoning tracking.</summary>
public sealed class ReasoningTotalsEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public long? ReportedTokens { get; set; }
}
