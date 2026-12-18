namespace CrystalCode.Engine.Sessions;

/// <summary>Logical main request timings, applied compactions and settled tool outcomes.</summary>
public sealed record SessionMetrics
{
    public long? FirstTokenTicks { get; init; }

    public long? RequestTicks { get; init; }

    public long? OutputTokens { get; init; }

    public long TimedOutputTokens { get; init; }

    public long TimedRequestTicks { get; init; }

    public int Retries { get; init; }

    public int Compactions { get; init; }

    public DateTimeOffset? LastCompactionUtc { get; init; }

    public long? LastCompactionTicks { get; init; }

    public int Succeeded { get; init; }

    public int Failed { get; init; }

    public int Rejected { get; init; }

    public double? GetOutputRate() => OutputTokens is { } tokens && RequestTicks is > 0
        ? (double)tokens * TimeSpan.TicksPerSecond / RequestTicks.Value : null;

    public double? GetAverageRate() => TimedRequestTicks > 0
        ? (double)TimedOutputTokens * TimeSpan.TicksPerSecond / TimedRequestTicks : null;

    public double? GetSuccessRate()
    {
        var total = (long)Succeeded + Failed + Rejected;
        return total > 0 ? 100d * Succeeded / total : null;
    }
}
