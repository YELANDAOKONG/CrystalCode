using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Provider-reported prompt cache totals of one session.</summary>
public sealed class CacheTotalsEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public long RequestCount { get; set; }

    public long? InputTokens { get; set; }

    public long? ReadTokens { get; set; }

    public long? WriteTokens { get; set; }

    public long? MissTokens { get; set; }

    public long ReadReports { get; set; }

    public long WriteReports { get; set; }

    public long InputReports { get; set; }

    public long MissReports { get; set; }

    public long ComparableRequests { get; set; }

    public long ComparableInputTokens { get; set; }

    public long ComparableReadTokens { get; set; }
}
