using System.Collections.Immutable;

using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Sessions;

/// <summary>Shared across turns. A late provider report belongs to its originating session.</summary>
internal sealed class SessionActivityLedger(
    SessionCacheUsage? initial = null, ImmutableList<SessionCacheUsageSample>? initialSamples = null,
    ImmutableList<ActivitySample>? activities = null)
{
    private readonly object _gate = new();
    private SessionCacheUsage? _usage = initial;
    private ImmutableList<SessionCacheUsageSample>? _samples = initialSamples;

    private ImmutableList<ActivitySample> _activities = activities ?? [];

    public void Record(ActivitySample sample, SessionCacheUsageSample? usage = null)
    {
        lock (_gate)
        {
            _activities = _activities.Add(sample);
            if (usage is not null)
            {
                _usage = (_usage ?? new SessionCacheUsage()).Add(usage);
                _samples = (_samples ?? ImmutableList<SessionCacheUsageSample>.Empty).Add(usage);
            }
        }
    }

    public (SessionCacheUsage? Usage, ImmutableList<SessionCacheUsageSample>? Samples, ImmutableList<ActivitySample> Activities) Snapshot()
    {
        lock (_gate)
        {
            return (_usage, _samples, _activities);
        }
    }
}
