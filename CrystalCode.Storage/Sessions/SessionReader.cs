using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions;

/// <summary>Reads a whole session and the narrower views of many sessions.</summary>
internal static class SessionReader
{
    private const string ParentScope = "";

    public static StoredSession? Load(
        SessionDbContext db, string id, bool includeContentParts = true, bool includeReasoningTotals = true,
        bool includeClassification = true, bool includeMetrics = true, bool includeActivities = true)
    {
        // Conversion opens older databases read-only and cannot add the missing columns.
        var headers = includeClassification
            ? db.Sessions
            : db.Sessions.FromSqlRaw("SELECT *, NULL AS Source, NULL AS Category FROM Sessions");
        var header = headers.AsNoTracking().SingleOrDefault(row => row.Id == id);
        if (header is null)
        {
            return null;
        }

        IQueryable<TranscriptItemEntity> transcriptRows = db.TranscriptItems
            .AsNoTracking()
            .Include(item => item.Segments);
        var rows = includeContentParts ? transcriptRows.Include(item => item.Content) : transcriptRows;
        var items = rows
            .Where(item => item.SessionId == id)
            .OrderBy(item => item.ChildId)
            .ThenBy(item => item.Stream)
            .ThenBy(item => item.Position)
            .AsSplitQuery()
            .ToList();
        foreach (var item in items)
        {
            item.Content.Sort(static (left, right) => left.Position.CompareTo(right.Position));
            item.Segments.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        }

        var transcripts = items.ToLookup(item => (item.ChildId, item.Stream));
        var todos = Ordered(db.Todos.Where(row => row.SessionId == id), static row => row.Position);
        var attachments = Ordered(db.Attachments.Where(row => row.SessionId == id), static row => row.Position);
        var tools = Ordered(db.ChildTools.Where(row => row.SessionId == id), static row => row.Position);
        var notes = Ordered(db.ChildNotes.Where(row => row.SessionId == id), static row => row.Position);
        var children = Ordered(db.ChildSessions.Where(row => row.SessionId == id), static row => row.Position)
            .Select(child => new StoredChild
            {
                Header = child,
                Tools = [.. tools.Where(tool => tool.ChildId == child.ChildId)],
                Notes = [.. notes.Where(note => note.ChildId == child.ChildId)],
                Items = [.. transcripts[(child.ChildId, TranscriptStream.Live)]],
                Archive = [.. transcripts[(child.ChildId, TranscriptStream.Archive)]],
                Todos = [.. todos.Where(todo => todo.ChildId == child.ChildId)],
                Attachments = [.. attachments.Where(attachment => attachment.ChildId == child.ChildId)]
            })
            .ToList();

        return new StoredSession
        {
            Header = header,
            Access = Ordered(db.AccessRules.Where(row => row.SessionId == id), static row => row.Position),
            DisabledTools = Ordered(db.DisabledTools.Where(row => row.SessionId == id), static row => row.Position),
            Items = [.. transcripts[(ParentScope, TranscriptStream.Live)]],
            Archive = [.. transcripts[(ParentScope, TranscriptStream.Archive)]],
            Attachments = [.. attachments.Where(attachment => attachment.ChildId == ParentScope)],
            Todos = [.. todos.Where(todo => todo.ChildId == ParentScope)],
            Children = children,
            Metrics = includeMetrics ? db.SessionMetrics.AsNoTracking().SingleOrDefault(row => row.SessionId == id) : null,
            ReasoningTotals = includeReasoningTotals
                ? db.ReasoningTotals.AsNoTracking().SingleOrDefault(row => row.SessionId == id)
                : null,
            CacheTotals = db.CacheTotals.AsNoTracking().SingleOrDefault(row => row.SessionId == id),
            CacheWrites = Ordered(db.CacheWrites.Where(row => row.SessionId == id), static row => row.Position),
            Activities = includeActivities ? Ordered(db.Activities.Where(row => row.SessionId == id), static row => row.Position) : [],
            CacheSamples = LoadSamples(db, id),
            Pursuit = LoadPursuit(db, id)
        };
    }

    public static IReadOnlyList<StoredSessionStats> ReadStats(
        SessionDbContext db,
        IReadOnlyCollection<string>? workspaces,
        DateTimeOffset? samplesSince)
    {
        var listed = db.Sessions.AsNoTracking().Where(row => row.Workspace != "" && row.ItemCount > 0);
        if (workspaces is not null)
        {
            listed = listed.Where(row => workspaces.Contains(row.Workspace));
        }

        var headers = (
            from session in listed
            join total in db.ReasoningTotals.AsNoTracking() on session.Id equals total.SessionId into reasoningTotals
            from reasoning in reasoningTotals.DefaultIfEmpty()
            select new { Header = session, Reasoning = reasoning }).ToList();
        var totals = (
            from total in db.CacheTotals.AsNoTracking()
            join session in listed on total.SessionId equals session.Id
            select total).ToDictionary(static total => total.SessionId);
        var writes = (
            from write in db.CacheWrites.AsNoTracking()
            join session in listed on write.SessionId equals session.Id
            orderby write.Position
            select write).ToLookup(static write => write.SessionId);
        var samples = (
            from sample in db.CacheSamples.AsNoTracking()
            join session in listed on sample.SessionId equals session.Id
            where samplesSince == null || sample.StartedUtc >= samplesSince
            orderby sample.Position
            select sample).ToList();
        var sampleWrites = (
            from write in db.CacheSampleWrites.AsNoTracking()
            join sample in db.CacheSamples on new { write.SessionId, write.SamplePosition }
                equals new { sample.SessionId, SamplePosition = sample.Position }
            join session in listed on write.SessionId equals session.Id
            where samplesSince == null || sample.StartedUtc >= samplesSince
            orderby write.Position
            select write).ToLookup(static write => (write.SessionId, write.SamplePosition));
        foreach (var sample in samples)
        {
            sample.Writes = [.. sampleWrites[(sample.SessionId, sample.Position)]];
        }

        var activities = (
            from activity in db.Activities.AsNoTracking()
            join session in listed on activity.SessionId equals session.Id
            where samplesSince == null || activity.StartedUtc >= samplesSince
            orderby activity.Position
            select activity).ToLookup(static activity => activity.SessionId);
        var samplesBySession = samples.ToLookup(static sample => sample.SessionId);
        var tools = (
            from item in db.TranscriptItems.AsNoTracking()
            join session in listed on item.SessionId equals session.Id
            where item.Kind == "tool_call" && item.Stream == TranscriptStream.Archive && item.Name != null
            group item by new { item.SessionId, item.Name } into calls
            select new { calls.Key.SessionId, calls.Key.Name, Count = calls.Count() }).ToList();
        var toolsBySession = tools.ToLookup(static call => call.SessionId);

        return
        [
            .. headers.Select(entry =>
            {
                var id = entry.Header.Id;
                return new StoredSessionStats(
                    entry.Header,
                    entry.Reasoning,
                    totals.GetValueOrDefault(id),
                    [.. writes[id]],
                    [.. activities[id]],
                    [.. samplesBySession[id]],
                    toolsBySession[id]
                        .Where(call => !string.IsNullOrWhiteSpace(call.Name))
                        .ToDictionary(static call => call.Name!, static call => call.Count, StringComparer.Ordinal));
            })
        ];
    }

    private static List<CacheSampleEntity> LoadSamples(SessionDbContext db, string id)
    {
        var samples = db.CacheSamples
            .AsNoTracking()
            .Include(sample => sample.Writes)
            .Where(sample => sample.SessionId == id)
            .OrderBy(sample => sample.Position)
            .AsSplitQuery()
            .ToList();
        foreach (var sample in samples)
        {
            sample.Writes.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        }

        return samples;
    }

    private static StoredPursuit? LoadPursuit(SessionDbContext db, string id)
    {
        var header = db.Pursuits.AsNoTracking().SingleOrDefault(row => row.SessionId == id);
        var checks = db.PursueChecks
            .AsNoTracking()
            .Include(check => check.Evidence)
            .Include(check => check.Waits)
            .Where(check => check.SessionId == id)
            .OrderBy(check => check.Position)
            .AsSplitQuery()
            .ToList();
        foreach (var check in checks)
        {
            check.Evidence.Sort(static (left, right) => left.Position.CompareTo(right.Position));
            check.Waits.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        }

        // History can outlive the objective that produced it, so it has no header of its own.
        return header is null && checks.Count == 0
            ? null
            : new StoredPursuit { Header = header ?? new PursuitEntity { SessionId = id }, Checks = checks };
    }

    private static List<T> Ordered<T>(IQueryable<T> rows, System.Linq.Expressions.Expression<Func<T, int>> position)
        where T : class =>
        rows.AsNoTracking().OrderBy(position).ToList();
}
