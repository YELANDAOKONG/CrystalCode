using System.Collections.Immutable;

using CrystalCode.Plugins.Clients;
using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Sessions;

internal sealed class ProviderUsageLedger
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Scope, string Provider, string Model), ProviderUsageSummary> _summaries = [];
    public SessionActivityLedger Activities { get; }

    public ProviderUsageLedger(
        string sessionId, SessionCacheUsage? cacheUsage = null, ImmutableList<SessionCacheUsageSample>? cacheSamples = null,
        ImmutableList<ActivitySample>? activities = null)
        : this(sessionId, new SessionActivityLedger(cacheUsage, cacheSamples, activities))
    {
    }

    private ProviderUsageLedger(string sessionId, SessionActivityLedger activities)
    {
        SessionId = sessionId;
        Activities = activities;
    }

    public object TurnIdentity { get; } = new();

    public string SessionId { get; }

    public ProviderUsageLedger NextTurn() => new(SessionId, Activities);

    public (SessionCacheUsage? Usage, ImmutableList<SessionCacheUsageSample>? Samples, ImmutableList<ActivitySample> Activities) CacheSnapshot() =>
        Activities.Snapshot();

    public void Record(ActivitySample request, ProviderRequestUsage usage)
    {
        var (scope, provider, model) = (request.Scope, request.Provider, request.Model);
        ArgumentException.ThrowIfNullOrEmpty(scope);
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(model);
        lock (_gate)
        {
            var key = (scope, provider, model);
            var writes = usage.CacheWritesByLifetime is { Count: > 0 } reported
                ? Array.AsReadOnly(reported.Select(value => new ProviderCacheWriteUsage(value.Key, value.Value, 1)).ToArray())
                : null;
            var hasUsage = usage.InputTokens.HasValue || usage.OutputTokens.HasValue
                || usage.ReasoningTokens.HasValue || usage.CacheReadTokens.HasValue || usage.CacheWriteTokens.HasValue
                || usage.UncachedInputTokens.HasValue || usage.CacheWritesByLifetime is { Count: > 0 };
            if (!_summaries.TryGetValue(key, out var previous))
            {
                previous = new ProviderUsageSummary(scope, provider, model, 0, 0, null, null, null, null, null);
            }

            var coverage = previous.Coverage;
            _summaries[key] = previous with
            {
                HttpAttempts = previous.HttpAttempts + usage.HttpAttempts,
                RequestCount = previous.RequestCount + 1,
                UsageReports = previous.UsageReports + (hasUsage ? 1 : 0),
                InputTokens = AddReported(previous.InputTokens, usage.InputTokens),
                OutputTokens = AddReported(previous.OutputTokens, usage.OutputTokens),
                ReasoningTokens = AddReported(previous.ReasoningTokens, usage.ReasoningTokens),
                CacheReadTokens = AddReported(previous.CacheReadTokens, usage.CacheReadTokens),
                CacheWriteTokens = AddReported(previous.CacheWriteTokens, usage.CacheWriteTokens),
                UncachedInputTokens = AddReported(previous.UncachedInputTokens, usage.UncachedInputTokens),
                Coverage = new ProviderUsageCoverage(
                    coverage.InputTokens + Reported(usage.InputTokens),
                    coverage.OutputTokens + Reported(usage.OutputTokens),
                    coverage.ReasoningTokens + Reported(usage.ReasoningTokens),
                    coverage.CacheReadTokens + Reported(usage.CacheReadTokens),
                    coverage.CacheWriteTokens + Reported(usage.CacheWriteTokens),
                    coverage.UncachedInputTokens + Reported(usage.UncachedInputTokens)),
                CacheWritesByLifetime = ProviderCacheWriteUsage.Add(previous.CacheWritesByLifetime, writes ?? [])
            };
            Activities.Record(request with
            {
                HttpAttempts = usage.HttpAttempts,
                InputTokens = usage.InputTokens, OutputTokens = usage.OutputTokens, ReasoningTokens = usage.ReasoningTokens
            }, new SessionCacheUsageSample(
                request.StartedUtc,
                usage.InputTokens,
                usage.CacheReadTokens,
                usage.CacheWriteTokens,
                writes,
                usage.UncachedInputTokens,
                scope,
                provider,
                model));
        }
    }

    public IReadOnlyList<ProviderUsageSummary> Snapshot()
    {
        lock (_gate)
        {
            return Array.AsReadOnly(_summaries.Values
                .OrderBy(static value => value.Scope, StringComparer.Ordinal)
                .ThenBy(static value => value.Provider, StringComparer.Ordinal)
                .ThenBy(static value => value.Model, StringComparer.Ordinal)
                .ToArray());
        }
    }

    private static long? AddReported(long? previous, long? next) =>
        previous is null ? next : next is null ? previous : previous.Value + next.Value;

    private static int Reported(long? count) => count.HasValue ? 1 : 0;
}
