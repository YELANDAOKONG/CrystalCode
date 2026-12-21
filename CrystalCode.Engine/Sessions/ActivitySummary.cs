using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Sessions;

/// <summary>Provider requests and logical rounds are separate measurements, never additive.</summary>
internal sealed record ActivitySummary(ActivitySummary.Group Key)
{
    internal readonly record struct Group(
        DateOnly Day, string? Workspace, string Kind, string? Scope, string? Provider, string? Model,
        string? Purpose, string? Name, string? Outcome);

    public int Count { get; private init; }
    public long? InputTokens { get; private init; }
    public long? OutputTokens { get; private init; }
    public long? ReasoningTokens { get; private init; }
    public int InputReports { get; private init; }
    public int OutputReports { get; private init; }
    public int ReasoningReports { get; private init; }
    public long? HttpAttempts { get; private init; }
    public long? DurationTicks { get; private init; }
    public long? FirstTokenTicks { get; private init; }
    public int FirstTokenReports { get; private init; }
    public long? BeforeTokens { get; private init; }
    public long? AfterTokens { get; private init; }

    internal sealed class Builder
    {
        private readonly Dictionary<Group, ActivitySummary> _groups = [];

        public void Include(string? workspace, ActivitySample sample)
        {
            var key = new Group(DateOnly.FromDateTime(sample.StartedUtc.UtcDateTime), workspace,
                sample.Kind, sample.Scope, sample.Provider, sample.Model, sample.Purpose, sample.Name, sample.Outcome);
            var current = _groups.GetValueOrDefault(key) ?? new ActivitySummary(key);
            _groups[key] = current with
            {
                Count = current.Count + 1,
                InputTokens = Add(current.InputTokens, sample.InputTokens),
                OutputTokens = Add(current.OutputTokens, sample.OutputTokens),
                ReasoningTokens = Add(current.ReasoningTokens, sample.ReasoningTokens),
                InputReports = current.InputReports + (sample.InputTokens.HasValue ? 1 : 0),
                OutputReports = current.OutputReports + (sample.OutputTokens.HasValue ? 1 : 0),
                ReasoningReports = current.ReasoningReports + (sample.ReasoningTokens.HasValue ? 1 : 0),
                HttpAttempts = Add(current.HttpAttempts, sample.HttpAttempts),
                DurationTicks = Add(current.DurationTicks, sample.DurationTicks),
                FirstTokenTicks = Add(current.FirstTokenTicks, sample.FirstTokenTicks),
                FirstTokenReports = current.FirstTokenReports + (sample.FirstTokenTicks.HasValue ? 1 : 0),
                BeforeTokens = Add(current.BeforeTokens, sample.BeforeTokens),
                AfterTokens = Add(current.AfterTokens, sample.AfterTokens)
            };
        }

        public IReadOnlyList<ActivitySummary> Build() => _groups.Values.ToList().AsReadOnly();

        private static long? Add(long? sum, long? value) => value.HasValue ? (sum ?? 0) + value : sum;
    }
}
