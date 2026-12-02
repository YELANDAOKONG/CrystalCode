using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>The pursued objective of a session and why it is not running.</summary>
public sealed class PursuitEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string? PursueId { get; set; }

    public string? RunId { get; set; }

    public string? Objective { get; set; }

    public string? Status { get; set; }

    public string? ReasonCode { get; set; }

    public string? Reason { get; set; }

    public int? Checks { get; set; }

    public int? Continuations { get; set; }

    public int? Stalls { get; set; }

    public string? NextStep { get; set; }
}
