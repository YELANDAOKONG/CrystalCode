using System.Text.Json.Serialization;

using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions;

/// <summary>One settled operation. Storage keys are not part of the interchange format.</summary>
public sealed record ActivitySample(string Kind, DateTimeOffset StartedUtc) : ISequenceRow
{
    [JsonIgnore]
    public string SessionId { get; internal init; } = string.Empty;
    [JsonIgnore]
    public int Position { get; internal init; }
    [JsonIgnore]
    public long Hash { get; internal init; }

    public string? TurnId { get; init; }
    public string? ChildId { get; init; }
    public string? Scope { get; init; }
    public string? Provider { get; init; }
    public string? Model { get; init; }
    public string? Purpose { get; init; }
    public string? Thinking { get; init; }
    public string? Tier { get; init; }
    public string? Speed { get; init; }
    public string? Name { get; init; }
    public string? Outcome { get; init; }
    public long? DurationTicks { get; init; }
    public long? FirstTokenTicks { get; init; }
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public long? ReasoningTokens { get; init; }
    public int? HttpAttempts { get; init; }
    public int? Retries { get; init; }
    public long? BeforeTokens { get; init; }
    public long? AfterTokens { get; init; }
}
