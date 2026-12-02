using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>A completed checker attempt, kept with the evidence it cited.</summary>
public sealed class PursueCheckEntity : ISequenceRow
{
    public string SessionId { get; set; } = string.Empty;

    public int Position { get; set; }

    public long Hash { get; set; }

    public string CheckId { get; set; } = string.Empty;

    public string ObjectiveId { get; set; } = string.Empty;

    public string RunId { get; set; } = string.Empty;

    public int CheckIndex { get; set; }

    public DateTimeOffset CheckedUtc { get; set; }

    public string Verdict { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string NextStep { get; set; } = string.Empty;

    public long? UsageInputTokens { get; set; }

    public long? UsageOutputTokens { get; set; }

    public long? UsageReasoningTokens { get; set; }

    public List<PursueEvidenceEntity> Evidence { get; set; } = [];

    public List<PursueWaitEntity> Waits { get; set; } = [];
}
