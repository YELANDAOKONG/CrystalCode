using System.Diagnostics;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Sessions.Children;

namespace CrystalCode.Engine.Sessions;

internal sealed class SessionEvents(ISessionObserver observer, SessionRecall recall)
{
    private readonly object _eventGate = new();
    private readonly AsyncLocal<string?> _requestOrigin = new();
    private readonly AsyncLocal<ChildTurnObserver?> _child = new();
    private SessionCacheUsage? _publishedCacheUsage;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private SessionMetricsTracker _metrics = new();

    public SessionMetrics Metrics
    {
        get
        {
            lock (_eventGate)
            {
                return _metrics.Snapshot;
            }
        }
    }

    public void RestoreMetrics(SessionMetrics? saved)
    {
        lock (_eventGate)
        {
            _metrics = new(saved);
        }
    }

    public void RecordCompaction()
    {
        lock (_eventGate)
        {
            _metrics.Compacted(_clock.Elapsed, DateTimeOffset.UtcNow);
        }
    }

    public void RecordRejection(string callId)
    {
        lock (_eventGate)
        {
            _metrics.Reject(Child?.InvocationId ?? Guid.Empty, callId);
        }
    }

    public ChildTurnObserver? Child => _child.Value;

    public void EnterChild(ChildTurnObserver child) => _child.Value = child;

    public void PublishToolEvent(SessionEvent value)
    {
        if (Child is { } child)
        {
            child.Emit(value);
            return;
        }

        Publish(value);
    }

    public IDisposable BeginOrigin(string? origin)
    {
        var previous = _requestOrigin.Value;
        _requestOrigin.Value = string.IsNullOrWhiteSpace(origin) ? null : origin;
        return new OriginScope(this, previous);
    }

    /// <summary>The origin of the current async flow, or null.</summary>
    public string? CurrentOrigin => _requestOrigin.Value;

    private sealed class OriginScope(SessionEvents session, string? previous) : IDisposable
    {
        public void Dispose() => session._requestOrigin.Value = previous;
    }

    public void ResetCache()
    {
        lock (_eventGate)
        {
            _publishedCacheUsage = null;
        }
    }

    public void PublishCacheUsage(ref ProviderUsageLedger ledger)
    {
        // Reports can finish concurrently. Read the active ledger in event order
        // so a slow child or auxiliary call cannot publish an older snapshot.
        lock (_eventGate)
        {
            var (usage, samples) = Volatile.Read(ref ledger).CacheSnapshot();
            if (!ReferenceEquals(usage, _publishedCacheUsage))
            {
                _publishedCacheUsage = usage;
                var last = samples?.FindLast(static sample => sample.Scope == "Main");
                Publish(new CacheUsageChanged(usage)
                {
                    LastMainRequest = last is null ? null : new SessionCacheUsage().Add(last)
                });
            }
        }
    }

    public void Publish(SessionEvent sessionEvent, ChildSessionStore? children = null)
    {
        if (sessionEvent is NoteWritten
            or ErrorWritten
            or HelpRequested
            or AccessReported
            or ModelsReported
            or StatusReported
            or StatsReported
            or TodosListed
            or ToolsListed
            or DocumentWritten)
        {
            recall.Close();
        }

        if (sessionEvent.Origin is null && _requestOrigin.Value is { } origin)
        {
            sessionEvent = sessionEvent with { Origin = origin };
        }

        lock (_eventGate)
        {
            _metrics.Observe(sessionEvent, _clock.Elapsed);
            observer.OnEvent(sessionEvent);
            if (sessionEvent is HistoryReplayed && children is not null)
            {
                foreach (var child in children.Snapshot())
                {
                    observer.OnEvent(new ChildSessionChanged(child, Guid.Empty));
                }
            }
        }
    }
}
