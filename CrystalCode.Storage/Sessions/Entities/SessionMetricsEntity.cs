using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

public sealed class SessionMetricsEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public long? FirstTokenTicks { get; set; }

    public long? RequestTicks { get; set; }

    public long? OutputTokens { get; set; }

    public long TimedOutputTokens { get; set; }

    public long TimedRequestTicks { get; set; }

    public int Retries { get; set; }

    public int Compactions { get; set; }

    public DateTimeOffset? LastCompactionUtc { get; set; }

    public long? LastCompactionTicks { get; set; }

    public int Succeeded { get; set; }

    public int Failed { get; set; }

    public int Rejected { get; set; }
}
