using System.Linq.Expressions;

using CrystalCode.Storage.Sessions.Entities;

using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// Saves a session inside a transaction the caller holds. Small lists are
/// replaced; transcripts, cache samples, and checker history are synchronized
/// so a save writes only what changed.
/// </summary>
internal static class SessionWriter
{
    private const string ParentScope = "";

    public static void Save(SessionDbContext db, StoredSession session)
    {
        var id = session.Header.Id;
        if (db.Sessions.Any(row => row.Id == id))
        {
            db.Sessions.Update(session.Header);
        }
        else
        {
            db.Sessions.Add(session.Header);
        }

        Replace(db.AccessRules, row => row.SessionId == id, session.Access, (row, position) =>
        {
            row.SessionId = id;
            row.Position = position;
        });
        Replace(db.DisabledTools, row => row.SessionId == id, session.DisabledTools, (row, position) =>
        {
            row.SessionId = id;
            row.Position = position;
        });
        Replace(db.Attachments, row => row.SessionId == id && row.ChildId == ParentScope, session.Attachments,
            (row, position) => KeyAttachment(row, id, ParentScope, position));
        Replace(db.Todos, row => row.SessionId == id && row.ChildId == ParentScope, session.Todos,
            (row, position) => KeyTodo(row, id, ParentScope, position));
        SyncTranscript(db, id, ParentScope, TranscriptStream.Live, session.Items);
        SyncTranscript(db, id, ParentScope, TranscriptStream.Archive, session.Archive);
        SaveChildren(db, id, session.Children);
        db.SessionMetrics.Where(row => row.SessionId == id).ExecuteDelete();
        if (session.Metrics is { } metrics)
        {
            metrics.SessionId = id;
            db.SessionMetrics.Add(metrics);
        }

        db.ReasoningTotals.Where(row => row.SessionId == id).ExecuteDelete();
        if (session.ReasoningTotals is { } reasoning)
        {
            reasoning.SessionId = id;
            db.ReasoningTotals.Add(reasoning);
        }

        SaveActivities(db, id, session.Activities);
        SaveCache(db, id, session);
        SavePursuit(db, id, session.Pursuit);
        db.SaveChanges();
    }

    private static void SaveChildren(SessionDbContext db, string id, IReadOnlyList<StoredChild> children)
    {
        var childIds = children.Select(child => child.Header.ChildId).ToArray();
        db.TranscriptItems
            .Where(row => row.SessionId == id && row.ChildId != ParentScope && !childIds.Contains(row.ChildId))
            .ExecuteDelete();

        var headers = new List<ChildSessionEntity>();
        var tools = new List<ChildToolEntity>();
        var notes = new List<ChildNoteEntity>();
        var todos = new List<TodoEntity>();
        var attachments = new List<AttachmentEntity>();
        for (var index = 0; index < children.Count; index++)
        {
            var child = children[index];
            var childId = child.Header.ChildId;
            child.Header.SessionId = id;
            child.Header.Position = index;
            headers.Add(child.Header);
            tools.AddRange(Keyed(child.Tools, (row, position) =>
            {
                row.SessionId = id;
                row.ChildId = childId;
                row.Position = position;
            }));
            notes.AddRange(Keyed(child.Notes, (row, position) =>
            {
                row.SessionId = id;
                row.ChildId = childId;
                row.Position = position;
            }));
            todos.AddRange(Keyed(child.Todos, (row, position) => KeyTodo(row, id, childId, position)));
            attachments.AddRange(Keyed(child.Attachments, (row, position) => KeyAttachment(row, id, childId, position)));
            SyncTranscript(db, id, childId, TranscriptStream.Live, child.Items);
            SyncTranscript(db, id, childId, TranscriptStream.Archive, child.Archive);
        }

        Replace(db.ChildSessions, row => row.SessionId == id, headers, static (_, _) => { });
        Replace(db.ChildTools, row => row.SessionId == id, tools, static (_, _) => { });
        Replace(db.ChildNotes, row => row.SessionId == id, notes, static (_, _) => { });
        Replace(db.Todos, row => row.SessionId == id && row.ChildId != ParentScope, todos, static (_, _) => { });
        Replace(db.Attachments, row => row.SessionId == id && row.ChildId != ParentScope, attachments, static (_, _) => { });
    }

    private static void SyncTranscript(
        SessionDbContext db,
        string id,
        string childId,
        TranscriptStream stream,
        IReadOnlyList<TranscriptItemEntity> items)
    {
        for (var position = 0; position < items.Count; position++)
        {
            var item = items[position];
            item.SessionId = id;
            item.ChildId = childId;
            item.Stream = stream;
            item.Position = position;
            for (var ordinal = 0; ordinal < item.Segments.Count; ordinal++)
            {
                var segment = item.Segments[ordinal];
                segment.SessionId = id;
                segment.ChildId = childId;
                segment.Stream = stream;
                segment.ItemPosition = position;
                segment.Position = ordinal;
            }

            for (var ordinal = 0; ordinal < item.Content.Count; ordinal++)
            {
                var part = item.Content[ordinal];
                part.SessionId = id;
                part.ChildId = childId;
                part.Stream = stream;
                part.ItemPosition = position;
                part.Position = ordinal;
            }

            item.Hash = RowHashes.Of(item);
        }

        SequenceSync.Apply(
            db.TranscriptItems,
            db.TranscriptItems.Where(row => row.SessionId == id && row.ChildId == childId && row.Stream == stream),
            items);
    }

    private static void SaveActivities(SessionDbContext db, string id, IReadOnlyList<ActivitySample> activities)
    {
        var rows = activities.Select((activity, position) => activity with
        {
            SessionId = id, Position = position, Hash = RowHashes.Of(activity)
        }).ToArray();
        SequenceSync.Apply(db.Activities, db.Activities.Where(row => row.SessionId == id), rows);
    }

    private static void SaveCache(SessionDbContext db, string id, StoredSession session)
    {
        db.CacheTotals.Where(row => row.SessionId == id).ExecuteDelete();
        if (session.CacheTotals is { } totals)
        {
            totals.SessionId = id;
            db.CacheTotals.Add(totals);
        }

        Replace(db.CacheWrites, row => row.SessionId == id, session.CacheWrites, (row, position) =>
        {
            row.SessionId = id;
            row.Position = position;
        });

        for (var position = 0; position < session.CacheSamples.Count; position++)
        {
            var sample = session.CacheSamples[position];
            sample.SessionId = id;
            sample.Position = position;
            for (var ordinal = 0; ordinal < sample.Writes.Count; ordinal++)
            {
                var write = sample.Writes[ordinal];
                write.SessionId = id;
                write.SamplePosition = position;
                write.Position = ordinal;
            }

            sample.Hash = RowHashes.Of(sample);
        }

        SequenceSync.Apply(
            db.CacheSamples,
            db.CacheSamples.Where(row => row.SessionId == id),
            session.CacheSamples);
    }

    private static void SavePursuit(SessionDbContext db, string id, StoredPursuit? pursuit)
    {
        db.Pursuits.Where(row => row.SessionId == id).ExecuteDelete();
        if (pursuit is null)
        {
            db.PursueChecks.Where(row => row.SessionId == id).ExecuteDelete();
            return;
        }

        pursuit.Header.SessionId = id;
        db.Pursuits.Add(pursuit.Header);
        for (var position = 0; position < pursuit.Checks.Count; position++)
        {
            var check = pursuit.Checks[position];
            check.SessionId = id;
            check.Position = position;
            for (var ordinal = 0; ordinal < check.Evidence.Count; ordinal++)
            {
                var evidence = check.Evidence[ordinal];
                evidence.SessionId = id;
                evidence.CheckPosition = position;
                evidence.Position = ordinal;
            }

            for (var ordinal = 0; ordinal < check.Waits.Count; ordinal++)
            {
                var wait = check.Waits[ordinal];
                wait.SessionId = id;
                wait.CheckPosition = position;
                wait.Position = ordinal;
            }

            check.Hash = RowHashes.Of(check);
        }

        SequenceSync.Apply(
            db.PursueChecks,
            db.PursueChecks.Where(row => row.SessionId == id),
            pursuit.Checks);
    }

    private static void KeyAttachment(AttachmentEntity row, string id, string childId, int position)
    {
        row.SessionId = id;
        row.ChildId = childId;
        row.Position = position;
    }

    private static void KeyTodo(TodoEntity row, string id, string childId, int position)
    {
        row.SessionId = id;
        row.ChildId = childId;
        row.Position = position;
    }

    private static void Replace<T>(
        DbSet<T> set,
        Expression<Func<T, bool>> scope,
        IReadOnlyList<T> rows,
        Action<T, int> key)
        where T : class
    {
        set.Where(scope).ExecuteDelete();
        for (var position = 0; position < rows.Count; position++)
        {
            key(rows[position], position);
        }

        set.AddRange(rows);
    }

    private static IReadOnlyList<T> Keyed<T>(IReadOnlyList<T> rows, Action<T, int> key)
    {
        for (var position = 0; position < rows.Count; position++)
        {
            key(rows[position], position);
        }

        return rows;
    }
}
