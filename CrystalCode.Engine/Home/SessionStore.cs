using System.Collections.Immutable;
using System.Data.Common;
using System.Text.Json;

using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Resources;
using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Persists sessions in the selected backend, with optional read-through to
/// the other backend. Per-session operating-system locks remain in the JSON
/// session directory regardless of the selected backend.
/// </summary>
public sealed class SessionStore
{
    private readonly CrystalHome _home;
    private readonly SessionStorageOptions _options;

    public SessionStore(CrystalHome home, SessionStorageOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(home);
        _home = home;
        _options = options ?? new SessionStorageOptions();
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    public void Save(SessionDocument document)
    {
        Save(document, updateTimestamp: true);
    }

    internal void SavePreservingTimestamps(SessionDocument document) => Save(document, updateTimestamp: false);

    public IReadOnlyList<string> ListIds() => ListIds(readOnly: false);

    public IReadOnlyList<string> ListIds(bool readOnly)
    {
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            return Database.ListIds(readOnly);
        }

        return EnumerateFiles()
            .Select(Path.GetFileNameWithoutExtension)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id!)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    public bool Exists(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var normalized = id.Trim();
        if (!IsValidId(normalized))
        {
            return false;
        }

        return _options.Storage == SessionStorageKind.Sqlite
            ? Database.Exists(normalized)
            : File.Exists(PathFor(normalized));
    }

    internal IReadOnlyList<string> ListConversionIds(string? id)
    {
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            return Database.ListConversionIds(id);
        }

        if (!Directory.Exists(_home.SessionsDirectory))
        {
            throw new DirectoryNotFoundException("The source JSON sessions directory does not exist or cannot be read.");
        }

        if (id is null)
        {
            return ListIds();
        }

        return File.Exists(PathFor(id)) || new FileInfo(PathFor(id)).LinkTarget is not null ? [id] : [];
    }

    internal SessionDocument LoadForConversion(string id)
    {
        if (!IsValidId(id) || !string.Equals(id, id.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidDataException("The source storage contains an invalid session id.");
        }

        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            var stored = Database.LoadForConversion(id);
            return stored is null
                ? throw new InvalidDataException("The source session no longer exists.")
                : SessionStorageMapper.Read(stored, strictAttachments: true);
        }

        var path = PathFor(id);
        if (new FileInfo(path).LinkTarget is not null || !TryRead(path, out var document, normalizeId: false))
        {
            throw new InvalidDataException("Could not read the source session as a regular JSON file.");
        }

        if (!string.Equals(document.Id, id, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The session id does not match the JSON file name.");
        }

        return document;
    }

    internal bool ConversionDestinationExists(string id, bool overwrite)
    {
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            return Database.ConversionDestinationExists(id);
        }

        var path = PathFor(id);
        if (Directory.Exists(path))
        {
            throw new IOException("The destination JSON session path is a directory.");
        }

        var isLink = new FileInfo(path).LinkTarget is not null;
        if (overwrite && !isLink && TryRead(path, out var existing, normalizeId: false)
            && !string.Equals(existing.Id, id, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The destination JSON file contains a different session id.");
        }

        return isLink || File.Exists(path);
    }

    internal bool TrySaveConversion(SessionDocument document, bool overwrite) =>
        Save(document, updateTimestamp: false, overwrite: overwrite, conversion: true);

    internal void ValidateConversion(SessionDocument document)
    {
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            SessionStorageMapper.Write(document, strict: true);
        }
    }

    private bool Save(SessionDocument document, bool updateTimestamp, bool overwrite = true, bool conversion = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        var id = document.Id?.Trim();
        if (string.IsNullOrWhiteSpace(id) || !IsValidId(id))
        {
            throw new ArgumentException("Session id is invalid.", nameof(document));
        }

        if (!conversion)
        {
            _home.EnsureCreated();
        }

        document.Id = id;
        if (updateTimestamp)
        {
            document.UpdatedUtc = DateTimeOffset.UtcNow;
            document.CreatedUtc ??= document.UpdatedUtc;
        }
        var stored = conversion ? document : CopyWithAttachments(document, PersistAttachments(document.Attachments));
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            try
            {
                return Database.TrySave(SessionStorageMapper.Write(stored, strict: conversion), overwrite);
            }
            catch (DbException exception)
            {
                throw new IOException("Session database could not be saved.", exception);
            }
        }

        return AtomicFile.WriteText(
            PathFor(id), JsonSerializer.Serialize(stored, HomeJson.Options), ownerOnly: true, overwrite: overwrite);
    }

    /// <summary>
    /// Claims a session for this process. False when another process or
    /// session already holds it.
    /// </summary>
    public bool TryLock(string id, out SessionLock sessionLock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var normalized = id.Trim();
        if (!IsValidId(normalized))
        {
            throw new ArgumentException("Session id is invalid.", nameof(id));
        }

        Directory.CreateDirectory(_home.SessionsDirectory);
        sessionLock = SessionLock.TryAcquire(
            normalized,
            Path.Combine(_home.SessionsDirectory, normalized + ".lock"))!;
        return sessionLock is not null;
    }

    public bool IsLocked(string id) =>
        IsValidId(id) && SessionLock.IsHeld(Path.Combine(_home.SessionsDirectory, id + ".lock"));

    internal (Dictionary<int, ImageAttachment> Images,
        Dictionary<(ResourceKind Kind, int Number), MultimodalContent> Resources) ReadAttachments(
        IEnumerable<SessionAttachmentDocument> attachments) =>
        SessionMapper.ReadAttachments(attachments, new AttachmentBlobStore(_home));

    /// <summary>
    /// Sets the operator title of an inactive session in the backend it was read from.
    /// False with no error means the session does not exist.
    /// </summary>
    public bool TrySetTitle(string id, string title, out string? error)
    {
        ArgumentNullException.ThrowIfNull(id);
        var normalized = id.Trim();
        error = null;
        if (!IsValidId(normalized))
        {
            return false;
        }

        var topic = SessionTopic.Normalize(title);
        if (topic is null)
        {
            error = "The session title must contain text.";
            return false;
        }

        return TryEdit(normalized, document =>
        {
            document.Topic = topic;
            document.TopicSource = "operator";
        }, out error);
    }

    public string? Move(string id, SessionCategory? category)
    {
        if (string.IsNullOrWhiteSpace(id) || !IsValidId(id) || id != id.Trim())
        {
            return "Invalid session id.";
        }

        var value = CategoryValue(category);
        return TryEdit(id, document => document.Category = value, out var error)
            ? null
            : error ?? "Session no longer available.";
    }

    internal static string? CategoryValue(SessionCategory? category) => category switch
    {
        null => null,
        SessionCategory.Interactive => "interactive",
        SessionCategory.Automation => "automation",
        SessionCategory.Archived => "archived",
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private bool TryEdit(string normalized, Action<SessionDocument> edit, out string? error)
    {
        error = null;
        if (!TryLock(normalized, out var sessionLock))
        {
            error = SessionResume.InUseMessage(normalized);
            return false;
        }

        using var held = sessionLock;
        if (!TryLoad(normalized, out var document, out var source)
            || !string.Equals(document.Id, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        edit(document);
        source.SavePreservingTimestamps(document);
        return true;
    }

    public bool TryLoad(string id, out SessionDocument document) => TryLoad(id, out document, out _);

    private bool TryLoad(string id, out SessionDocument document, out SessionStore source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        document = null!;
        source = this;
        var normalized = id.Trim();
        if (!IsValidId(normalized))
        {
            return false;
        }

        var fromSqlite = _options.Storage == SessionStorageKind.Sqlite;
        SessionDocument? primary = null;
        if (fromSqlite)
        {
            if (Database.TryLoad(normalized, out var stored))
            {
                primary = SessionStorageMapper.Read(stored);
            }
        }
        else if (TryRead(PathFor(normalized), out var json))
        {
            primary = json;
        }

        if (!_options.SearchAllBackends)
        {
            if (primary is null)
            {
                return false;
            }

            document = primary;
            return true;
        }

        var otherKind = fromSqlite ? SessionStorageKind.Json : SessionStorageKind.Sqlite;
        var other = new SessionStore(_home, new SessionStorageOptions(otherKind));
        if (!other.TryLoad(normalized, out var secondary))
        {
            if (primary is null)
            {
                return false;
            }

            document = primary;
            return true;
        }

        if (primary is null
            || (secondary.UpdatedUtc ?? DateTimeOffset.MinValue)
                > (primary.UpdatedUtc ?? DateTimeOffset.MinValue))
        {
            document = secondary;
            source = other;
        }
        else
        {
            document = primary;
        }

        return true;
    }

    public bool TryLoadLatest(string workspaceRoot, out SessionDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        document = null!;
        var workspace = Path.GetFullPath(workspaceRoot);
        var matchesWorkspace = WorkspaceFilter(workspace);
        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            var workspaces = Database.ListWorkspaces().Where(matchesWorkspace).ToArray();
            SessionDocument? sqliteLatestCandidate = workspaces.Length > 0 && Database.TryLatestId(workspaces, out var latestId)
                && TryLoad(latestId, out var loaded) ? loaded : null;
            if (_options.SearchAllBackends
                && new SessionStore(_home, new SessionStorageOptions(SessionStorageKind.Json))
                    .TryLoadLatest(workspaceRoot, out var jsonLatest)
                && (sqliteLatestCandidate is null || (jsonLatest.UpdatedUtc ?? DateTimeOffset.MinValue)
                    > (sqliteLatestCandidate.UpdatedUtc ?? DateTimeOffset.MinValue)))
            {
                sqliteLatestCandidate = jsonLatest;
            }

            if (sqliteLatestCandidate is null)
            {
                return false;
            }

            document = sqliteLatestCandidate;
            return true;
        }

        SessionDocument? latest = null;
        foreach (var path in EnumerateFiles())
        {
            if (!TryRead(path, out var candidate)
                || string.IsNullOrWhiteSpace(candidate.Workspace))
            {
                continue;
            }

            if (!matchesWorkspace(candidate.Workspace))
            {
                continue;
            }

            if (latest is null
                || (candidate.UpdatedUtc ?? DateTimeOffset.MinValue)
                    > (latest.UpdatedUtc ?? DateTimeOffset.MinValue))
            {
                latest = candidate;
            }
        }

        if (_options.SearchAllBackends)
        {
            var sqlite = new SessionStore(_home, new SessionStorageOptions(SessionStorageKind.Sqlite));
            var workspaces = sqlite.Database.ListWorkspaces().Where(matchesWorkspace).ToArray();
            if (workspaces.Length > 0 && sqlite.Database.TryLatestId(workspaces, out var sqliteId)
                && sqlite.TryLoad(sqliteId, out var sqliteLatest)
                && (latest is null || (sqliteLatest.UpdatedUtc ?? DateTimeOffset.MinValue)
                    > (latest.UpdatedUtc ?? DateTimeOffset.MinValue)))
            {
                latest = sqliteLatest;
            }
        }

        if (latest is null)
        {
            return false;
        }

        document = latest;
        return true;
    }

    public IReadOnlyList<SessionSummary> List(string? workspaceRoot = null)
    {
        var primary = _options.Storage == SessionStorageKind.Sqlite
            ? Database.List(MatchingWorkspaces(workspaceRoot))
                .Select(Summarize)
                .ToArray()
            : ReadListed(workspaceRoot)
                .Select(entry => Summarize(entry.Document))
                .ToArray();
        if (!_options.SearchAllBackends)
        {
            return OrderSummaries(primary);
        }

        var otherKind = _options.Storage == SessionStorageKind.Sqlite
            ? SessionStorageKind.Json
            : SessionStorageKind.Sqlite;
        var other = new SessionStore(_home, _options with { Storage = otherKind, SearchAllBackends = false });
        return OrderSummaries(primary.Concat(other.List(workspaceRoot))
            .GroupBy(static summary => summary.Id, StringComparer.Ordinal)
            .Select(static group => group.OrderByDescending(summary => summary.UpdatedUtc ?? DateTimeOffset.MinValue).First()));
    }

    private static IReadOnlyList<SessionSummary> OrderSummaries(IEnumerable<SessionSummary> summaries) =>
        summaries.OrderByDescending(session => session.UpdatedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(session => session.Id, StringComparer.Ordinal)
            .ToArray();

    internal IEnumerable<(string Id, SessionDocument Document)> ReadForStats(
        string? workspaceRoot,
        DateTimeOffset? cutoff = null)
    {
        if (_options.SearchAllBackends)
        {
            var selected = new SessionStore(_home, new SessionStorageOptions(_options.Storage));
            var otherKind = _options.Storage == SessionStorageKind.Sqlite
                ? SessionStorageKind.Json
                : SessionStorageKind.Sqlite;
            var other = new SessionStore(_home, new SessionStorageOptions(otherKind));
            foreach (var entry in selected.ReadForStats(workspaceRoot, cutoff)
                .Concat(other.ReadForStats(workspaceRoot, cutoff))
                .GroupBy(static entry => entry.Id, StringComparer.Ordinal)
                .Select(static group => group.OrderByDescending(entry => entry.Document.UpdatedUtc ?? DateTimeOffset.MinValue).First()))
            {
                yield return entry;
            }

            yield break;
        }

        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            foreach (var stats in Database.ReadStats(MatchingWorkspaces(workspaceRoot), cutoff))
            {
                var header = stats.Header;
                var cache = ReadStatsCache(stats);
                yield return (header.Id, new SessionDocument
                {
                    Id = header.Id,
                    Workspace = header.Workspace,
                    PlanMode = header.PlanMode,
                    Mode = header.Mode,
                    CreatedUtc = header.CreatedUtc,
                    UpdatedUtc = header.UpdatedUtc,
                    UserTurns = header.UserTurns,
                    ModelCalls = header.ModelCalls,
                    ToolCalls = header.ToolCalls,
                    Items = [],
                    Archive = stats.ToolCounts.SelectMany(pair => Enumerable.Repeat(
                        new SessionItemDocument { Kind = "tool_call", Name = pair.Key }, pair.Value)).ToList(),
                    Usage = StatsUsage(header.UsageInputTokens, header.UsageOutputTokens, header.UsageReasoningTokens),
                    CumulativeUsage = StatsUsage(header.CumulativeInputTokens, header.CumulativeOutputTokens, header.CumulativeReasoningTokens),
                    ReasoningStats = SessionStorageMapper.ReadReasoningStats(stats.ReasoningTotals),
                    Activities = stats.Activities.ToImmutableList(),
                    CacheUsage = cache,
                    CacheUsageSamples = stats.CacheSamples.Select(sample => new SessionCacheUsageSample(
                        sample.StartedUtc,
                        sample.InputTokens,
                        sample.ReadTokens,
                        sample.WriteTokens,
                        sample.Writes.Select(write => new ProviderCacheWriteUsage(write.LifetimeSeconds, write.Tokens, write.Reports)).ToArray(),
                        sample.UncachedInputTokens,
                        sample.Scope,
                        sample.Provider,
                        sample.Model)).ToImmutableList()
                });
            }

            yield break;
        }

        foreach (var (path, document) in ReadListed(workspaceRoot))
        {
            var id = document.Id!;
            if (string.Equals(path, PathFor(id), StringComparison.Ordinal))
            {
                yield return (id, document);
            }
            // A copied or renamed file can list an id that resolves to another file.
            else if (TryLoad(id, out var identified))
            {
                yield return (id, identified);
            }
        }
    }

    private IEnumerable<(string Path, SessionDocument Document)> ReadListed(string? workspaceRoot)
    {
        var matchesWorkspace = string.IsNullOrWhiteSpace(workspaceRoot)
            ? null
            : WorkspaceFilter(Path.GetFullPath(workspaceRoot));
        foreach (var path in EnumerateFiles())
        {
            if (!TryRead(path, out var document)
                || string.IsNullOrWhiteSpace(document.Workspace)
                || document.Items.Count == 0
                || (matchesWorkspace is not null && !matchesWorkspace(document.Workspace)))
            {
                continue;
            }

            yield return (path, document);
        }
    }

    /// <summary>The summary of one saved session with content, without listing the others.</summary>
    public bool TrySummarize(string id, out SessionSummary summary)
    {
        summary = null!;
        if (_options.SearchAllBackends)
        {
            if (!TryLoad(id, out var selected)
                || string.IsNullOrWhiteSpace(selected.Workspace)
                || selected.Items.Count == 0)
            {
                return false;
            }

            summary = Summarize(selected);
            return true;
        }

        if (_options.Storage == SessionStorageKind.Sqlite)
        {
            if (!Database.TrySummarize(id, out var row))
            {
                return false;
            }

            summary = Summarize(row);
            return true;
        }

        if (!TryLoad(id, out var document)
            || string.IsNullOrWhiteSpace(document.Workspace)
            || document.Items.Count == 0)
        {
            return false;
        }

        summary = Summarize(document);
        return true;
    }

    private SessionSummary Summarize(StoredSessionSummary row) =>
        new(row.Id, row.Workspace!, row.PlanMode, row.CreatedUtc, row.UpdatedUtc,
            Math.Max(0, row.UserTurns), row.FirstUserText, row.Mode, SessionTopic.Normalize(row.Topic),
            row.Source, row.Category)
        {
            ConfiguredDefault = _options.CategoryFor(row.Source)
        };

    private SessionSummary Summarize(SessionDocument document) =>
        new(
            document.Id!,
            document.Workspace!,
            document.PlanMode,
            document.CreatedUtc,
            document.UpdatedUtc,
            Math.Max(0, document.UserTurns),
            FirstUserText(document),
            document.Mode,
            SessionTopic.Normalize(document.Topic),
            document.Source,
            document.Category)
        {
            ConfiguredDefault = _options.CategoryFor(document.Source)
        };

    private IEnumerable<string> EnumerateFiles()
    {
        if (!Directory.Exists(_home.SessionsDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(_home.SessionsDirectory, "*.json");
    }

    private SessionDatabase Database => new(Path.Combine(_home.Root, "sessions.db"));

    private IReadOnlyCollection<string>? MatchingWorkspaces(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return null;
        }

        var matches = WorkspaceFilter(Path.GetFullPath(workspaceRoot));
        return Database.ListWorkspaces().Where(matches).ToArray();
    }

    private static SessionUsageDocument? StatsUsage(long? input, long? output, long? reasoning) =>
        input is null && output is null && reasoning is null
            ? null
            : new SessionUsageDocument
            {
                InputTokenCount = input ?? 0,
                OutputTokenCount = output ?? 0,
                ReasoningTokenCount = reasoning
            };

    private static SessionCacheUsage? ReadStatsCache(StoredSessionStats stats)
    {
        var totals = stats.CacheTotals;
        if (totals is null)
        {
            return null;
        }

        return new SessionCacheUsage
        {
            RequestCount = totals.RequestCount,
            InputTokens = totals.InputTokens,
            ReadTokens = totals.ReadTokens,
            WriteTokens = totals.WriteTokens,
            MissTokens = totals.MissTokens,
            ReadReports = totals.ReadReports,
            WriteReports = totals.WriteReports,
            InputReports = totals.InputReports,
            MissReports = totals.MissReports,
            ComparableRequests = totals.ComparableRequests,
            ComparableInputTokens = totals.ComparableInputTokens,
            ComparableReadTokens = totals.ComparableReadTokens,
            WritesByLifetime = stats.CacheWrites
                .Select(write => new ProviderCacheWriteUsage(write.LifetimeSeconds, write.Tokens, write.Reports)).ToArray()
        };
    }

    private bool TryRead(string path, out SessionDocument document, bool normalizeId = true)
    {
        document = null!;
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var parsed = ReadDocument(stream);
            if (parsed is null
                || string.IsNullOrWhiteSpace(parsed.Id)
                || !IsValidId(parsed.Id.Trim())
                || parsed.Items is null
                || parsed.Activities is null
                || parsed.Activities.Any(static sample => sample is null || string.IsNullOrWhiteSpace(sample.Kind))
                || parsed.Todos is null)
            {
                return false;
            }

            if (normalizeId)
            {
                parsed.Id = parsed.Id.Trim();
                parsed.Attachments ??= [];
            }

            document = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static SessionDocument? ReadDocument(FileStream stream)
    {
        try
        {
            return JsonSerializer.Deserialize<SessionDocument>(stream, HomeJson.Options);
        }
        catch (JsonException)
        {
            // Keep reading imported UTF-16 and UTF-32 files that ReadAllText accepted.
            stream.Position = 0;
            var prefix = new byte[4];
            var header = prefix.AsSpan(0, stream.ReadAtLeast(prefix, prefix.Length, false));
            if (header is not ([0xff, 0xfe, ..] or [0xfe, 0xff, ..] or [0, 0, 0xfe, 0xff]))
            {
                throw;
            }

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<SessionDocument>(reader.ReadToEnd(), HomeJson.Options);
        }
    }

    private static string FirstUserText(SessionDocument document)
    {
        var text = FirstUserMessage(document.Archive) ?? FirstUserMessage(document.Items);
        return string.IsNullOrWhiteSpace(text)
            ? "compacted conversation"
            : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? FirstUserMessage(IReadOnlyList<SessionItemDocument>? items) =>
        items?.FirstOrDefault(
            item => string.Equals(item.Kind, "message", StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase))?.BodyText;

    private static Func<string, bool> WorkspaceFilter(string workspace)
    {
        var canonical = CanonicalWorkspace(workspace);
        // Resolve aliases again on the next scan because symlink targets can change.
        var matches = new Dictionary<string, bool>(StringComparer.Ordinal);
        return candidate =>
        {
            if (!matches.TryGetValue(candidate, out var match))
            {
                match = canonical is not null && (string.Equals(candidate, workspace, StringComparison.Ordinal)
                    || string.Equals(CanonicalWorkspace(candidate), canonical, StringComparison.Ordinal));
                matches.Add(candidate, match);
            }

            return match;
        };
    }

    private static string? CanonicalWorkspace(string path)
    {
        try
        {
            return Workspace.Canonicalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return null;
        }
    }

    internal static bool IsValidId(string id) =>
        id.Length > 0
        && id is not "." and not ".."
        && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !id.Contains('/')
        && !id.Contains('\\');

    private string PathFor(string id) =>
        Path.Combine(_home.SessionsDirectory, id + ".json");

    internal SessionAttachmentDocument[] InlineAttachments(IEnumerable<SessionAttachmentDocument> attachments)
    {
        var store = new AttachmentBlobStore(_home);
        return [.. attachments.Select(attachment => SessionMapper.ReadData(attachment, store) is { } data
            ? attachment with { Data = data, ContentHash = null }
            : attachment)];
    }

    private List<SessionAttachmentDocument> PersistAttachments(IEnumerable<SessionAttachmentDocument> attachments)
    {
        var store = new AttachmentBlobStore(_home);
        var persisted = new List<SessionAttachmentDocument>();
        foreach (var attachment in attachments)
        {
            if (attachment is null
                || attachment.Number <= 0
                || string.IsNullOrWhiteSpace(attachment.MimeType)
                || !ResourceKinds.All.Contains(attachment.Kind))
            {
                continue;
            }

            if (attachment.Data is { Length: > 0 } data)
            {
                if (!ResourceFile.MatchesMimeType(attachment.Kind, attachment.MimeType, data))
                {
                    continue;
                }

                persisted.Add(attachment with
                {
                    ContentHash = store.Store(attachment.Kind, data, attachment.MimeType),
                    Data = null,
                    Uri = null
                });
                continue;
            }

            persisted.Add(attachment with { Data = null });
        }

        return persisted;
    }

    private SessionDocument CopyWithAttachments(
        SessionDocument source,
        List<SessionAttachmentDocument> attachments) => new()
    {
        Id = source.Id,
        Workspace = source.Workspace,
        PlanMode = source.PlanMode,
        Mode = source.Mode,
        Access = source.Access,
        DisabledBuiltInTools = source.DisabledBuiltInTools,
        CreatedUtc = source.CreatedUtc,
        UpdatedUtc = source.UpdatedUtc,
        Items = source.Items,
        Archive = source.Archive,
        AttachmentMarkersTagged = source.AttachmentMarkersTagged,
        Attachments = attachments,
        Todos = source.Todos,
        UserTurns = source.UserTurns,
        ModelCalls = source.ModelCalls,
        ToolCalls = source.ToolCalls,
        Usage = source.Usage,
        CumulativeUsage = source.CumulativeUsage,
        Activities = source.Activities,
        Metrics = source.Metrics,
        ReasoningStats = source.ReasoningStats,
        CacheUsage = source.CacheUsage,
        CacheUsageSamples = source.CacheUsageSamples,
        Topic = source.Topic,
        Source = source.Source,
        Category = source.Category,
        TopicSource = source.TopicSource,
        Pursue = source.Pursue,
        Children = source.Children.Select(child => child with
        {
            Items = child.Items.ToArray(), Archive = child.Archive.ToArray(),
            Attachments = PersistAttachments(child.Attachments).ToArray(),
            Usage = CloneUsage(child.Usage),
            CumulativeUsage = CloneUsage(child.CumulativeUsage),
            Notes = child.Notes.ToArray()
        }).ToList()
    };

    private static SessionUsageDocument? CloneUsage(SessionUsageDocument? usage) => usage is null
        ? null
        : new SessionUsageDocument
        {
            InputTokenCount = usage.InputTokenCount,
            OutputTokenCount = usage.OutputTokenCount,
            ReasoningTokenCount = usage.ReasoningTokenCount
        };
}
