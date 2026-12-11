using System.Data;

using CrystalCode.Storage.Infrastructure;
using CrystalCode.Storage.Sessions.Entities;
using CrystalCode.Storage.Sessions.Models;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// The saved-session database: one SQLite file with a relational schema. Every
/// call opens its own short-lived connection, so a process can hold any number
/// of instances and several processes can share the file. A save is one
/// transaction that takes the write lock first, so concurrent saves queue
/// instead of failing.
/// </summary>
public sealed class SessionDatabase
{
    /// <summary>The current session schema version.</summary>
    public const int SchemaVersion = 4;

    private static readonly object PrepareGate = new();
    private static readonly HashSet<string> Prepared = new(StringComparer.Ordinal);

    private readonly string _path;
    private readonly DbContextOptions<SessionDbContext> _options;

    public SessionDatabase(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _options = new DbContextOptionsBuilder<SessionDbContext>()
            .UseSqlite(SqliteDatabaseFile.ConnectionString(_path))
            .AddInterceptors(SqlitePragmaInterceptor.Instance)
            .Options;
    }

    public string FilePath => _path;

    public void Save(StoredSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(session.Header);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Header.Id);
        using var db = Open();
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        using var transaction = connection.BeginTransaction(deferred: false);
        db.Database.UseTransaction(transaction);
        SessionWriter.Save(db, session);
        transaction.Commit();
    }

    public bool TryLoad(string id, out StoredSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var db = Open();
        session = SessionReader.Load(db, id)!;
        return session is not null;
    }

    public bool Exists(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var db = Open();
        return db.Sessions.Any(row => row.Id == id);
    }

    public IReadOnlyList<string> ListIds() => ListIds(readOnly: false);

    public IReadOnlyList<string> ListIds(bool readOnly)
    {
        if (readOnly && !SqliteDatabaseFile.IsAvailableForRead(_path))
        {
            return [];
        }

        using var db = readOnly ? OpenReadOnly() : Open();
        return db.Sessions.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Id).ToList();
    }

    private SessionDbContext OpenReadOnly()
    {
        // Readline may request candidates repeatedly. Skip database preparation
        // and use a short timeout in case another process holds the file.
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1
        };
        var options = new DbContextOptionsBuilder<SessionDbContext>().UseSqlite(connection.ToString()).Options;
        return new SessionDbContext(options);
    }

    /// <summary>The distinct workspace paths as saved, for the caller to match against.</summary>
    public IReadOnlyList<string> ListWorkspaces()
    {
        using var db = Open();
        return db.Sessions.AsNoTracking().Where(row => row.Workspace != "").Select(row => row.Workspace!).Distinct().ToList();
    }

    /// <summary>
    /// Sessions with content, newest first. Null <paramref name="workspaces"/>
    /// lists every workspace.
    /// </summary>
    public IReadOnlyList<StoredSessionSummary> List(IReadOnlyCollection<string>? workspaces)
    {
        using var db = Open();
        var listed = db.Sessions.AsNoTracking().Where(row => row.Workspace != "" && row.ItemCount > 0);
        if (workspaces is not null)
        {
            listed = listed.Where(row => workspaces.Contains(row.Workspace));
        }

        return listed
            .OrderByDescending(row => row.UpdatedUtc)
            .ThenBy(row => row.Id)
            .Select(Summary)
            .ToList();
    }

    public bool TrySummarize(string id, out StoredSessionSummary summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var db = Open();
        summary = db.Sessions
            .AsNoTracking()
            .Where(row => row.Id == id && row.Workspace != "" && row.ItemCount > 0)
            .Select(Summary)
            .SingleOrDefault()!;
        return summary is not null;
    }

    /// <summary>The most recently updated session of the given workspaces, with or without content.</summary>
    public bool TryLatestId(IReadOnlyCollection<string> workspaces, out string id)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        using var db = Open();
        id = db.Sessions
            .AsNoTracking()
            .Where(row => workspaces.Contains(row.Workspace))
            .OrderByDescending(row => row.UpdatedUtc)
            .ThenBy(row => row.Id)
            .Select(row => row.Id)
            .FirstOrDefault()!;
        return id is not null;
    }

    /// <param name="workspaces">Null reads every workspace.</param>
    /// <param name="samplesSince">Cache samples older than this are not read. Null reads all.</param>
    public IReadOnlyList<StoredSessionStats> ReadStats(
        IReadOnlyCollection<string>? workspaces,
        DateTimeOffset? samplesSince)
    {
        using var db = Open();
        return SessionReader.ReadStats(db, workspaces, samplesSince);
    }

    private static readonly System.Linq.Expressions.Expression<Func<SessionEntity, StoredSessionSummary>> Summary =
        row => new StoredSessionSummary(
            row.Id,
            row.Workspace!,
            row.PlanMode,
            row.CreatedUtc,
            row.UpdatedUtc,
            row.UserTurns,
            row.FirstUserText,
            row.Mode,
            row.Topic);

    private SessionDbContext Open()
    {
        Prepare();
        var db = new SessionDbContext(_options);
        try
        {
            // One connection for the whole call: each query would otherwise open its own.
            db.Database.OpenConnection();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    private void Prepare()
    {
        lock (PrepareGate)
        {
            if (Prepared.Contains(_path))
            {
                return;
            }

            SqliteDatabaseFile.EnsureExists(_path);
            using var db = new SessionDbContext(_options);
            SqliteSchema.Ensure(db, SchemaVersion, TranscriptModel.UpgradeContentParts);
            Prepared.Add(_path);
        }
    }
}
