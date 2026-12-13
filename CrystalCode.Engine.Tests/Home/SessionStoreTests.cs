using System.Text;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;

using Xunit;

namespace CrystalCode.Engine.Tests.Home;

public sealed class SessionStoreTests
{
    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void Move_PreservesCreationSourceAndTimestamps(SessionStorageKind kind)
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(kind));
        store.Save(new SessionDocument
        {
            Id = "saved",
            Source = "run",
            Workspace = home.Root,
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "task" }]
        });
        var original = Assert.Single(store.List());
        Assert.Equal(SessionCategory.Automation, original.Category);
        Assert.Null(store.Move(original.Id, SessionCategory.Interactive));
        Assert.True(store.TrySummarize(original.Id, out var moved));
        Assert.Equal(original with { CategoryOverride = "interactive" }, moved);
        Assert.Equal(SessionCategory.Interactive, moved.Category);
        Assert.True(store.TryLock(original.Id, out var held));
        using (held)
        {
            Assert.NotNull(store.Move(original.Id, null));
        }

        Assert.Null(store.Move(original.Id, SessionCategory.Archived));
        var archived = Assert.Single(store.List());
        Assert.Equal(original with { CategoryOverride = "archived" }, archived);
        Assert.Equal(SessionCategory.Archived, archived.Category);
        Assert.Null(store.Move(original.Id, null));
        Assert.Equal(original, Assert.Single(store.List()));
    }

    [Fact]
    public void Save_ThenLoadLatestForWorkspace()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        var first = new SessionDocument
        {
            Id = "aaaa",
            Workspace = "/tmp/one",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "old" }]
        };
        var second = new SessionDocument
        {
            Id = "bbbb",
            Workspace = "/tmp/one",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "new" }]
        };
        store.Save(first);
        Thread.Sleep(20);
        store.Save(second);

        Assert.True(store.TryLoadLatest("/tmp/one", out var latest));
        Assert.Equal("bbbb", latest.Id);
        Assert.True(store.TryLoad("aaaa", out var loaded));
        Assert.Equal("old", loaded.Items[0].Text);
    }

    [Fact]
    public void TryLock_RefusesASecondHolderUntilTheFirstDisposes()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));

        Assert.False(store.IsLocked("aaaa"));
        Assert.False(File.Exists(Path.Combine(home.Home.SessionsDirectory, "aaaa.lock")));
        Assert.True(store.TryLock("aaaa", out var first));
        Assert.True(new SessionStore(home.Home).IsLocked("aaaa"));
        Assert.False(new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json)).TryLock("aaaa", out _));
        Assert.True(store.TryLock("bbbb", out var other));
        other.Dispose();

        first.Dispose();
        Assert.False(store.IsLocked("aaaa"));
        Assert.True(store.TryLock("aaaa", out var again));
        again.Dispose();
    }

    [Fact]
    public void TryLoadLatest_MatchesAWorkspaceReachedThroughAnAncestorLink()
    {
        using var home = new TemporaryHome();
        using var root = new TemporaryWorkspace();
        var realParent = Path.Combine(root.Path, "private", "project");
        Directory.CreateDirectory(realParent);
        var ancestor = Path.Combine(root.Path, "var");
        Directory.CreateSymbolicLink(ancestor, Path.Combine(root.Path, "private"));
        var viaLink = Path.Combine(ancestor, "project");
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(new SessionDocument
        {
            Id = "linkws01",
            Workspace = Workspace.Canonicalize(realParent),
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "hi" }]
        });

        Assert.True(store.TryLoadLatest(viaLink, out var latest));
        Assert.Equal("linkws01", latest.Id);
        Assert.Single(store.List(viaLink));
    }

    [Fact]
    public void List_ResolvesSavedWorkspaceAliasAgainAfterRetargeting()
    {
        using var home = new TemporaryHome();
        using var first = new TemporaryWorkspace();
        using var second = new TemporaryWorkspace();
        home.Home.EnsureCreated();
        var alias = Path.Combine(home.Home.Root, "workspace-alias");
        Directory.CreateSymbolicLink(alias, first.Path);
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(new SessionDocument
        {
            Id = "alias-session",
            Workspace = alias,
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "hi" }]
        });

        Assert.Single(store.List(first.Path));
        Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, second.Path);

        Assert.Empty(store.List(first.Path));
        Assert.Single(store.List(second.Path));
    }

    [Fact]
    public void TryLoad_IsFalseWhenMissing()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));

        Assert.False(store.TryLoad("missing", out _));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsUsageAndCounts()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(
            new SessionDocument
            {
                Id = "cccc",
                Workspace = "/tmp/one",
                UserTurns = 3,
                ModelCalls = 4,
                ToolCalls = 7,
                Usage = new SessionUsageDocument
                {
                    InputTokenCount = 1200,
                    OutputTokenCount = 80,
                    ReasoningTokenCount = 12
                },
                CumulativeUsage = new SessionUsageDocument
                {
                    InputTokenCount = 4000,
                    OutputTokenCount = 300,
                    ReasoningTokenCount = 50
                },
                Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "hi" }]
            });

        Assert.True(store.TryLoad("cccc", out var loaded));
        Assert.Equal(3, loaded.UserTurns);
        Assert.Equal(4, loaded.ModelCalls);
        Assert.Equal(7, loaded.ToolCalls);
        Assert.NotNull(loaded.Usage);
        Assert.Equal(1200, loaded.Usage.InputTokenCount);
        Assert.Equal(80, loaded.Usage.OutputTokenCount);
        Assert.Equal(12, loaded.Usage.ReasoningTokenCount);
        Assert.NotNull(loaded.CumulativeUsage);
        Assert.Equal(4000, loaded.CumulativeUsage.InputTokenCount);
        Assert.Equal(300, loaded.CumulativeUsage.OutputTokenCount);
        Assert.Equal(50, loaded.CumulativeUsage.ReasoningTokenCount);
    }

    [Fact]
    public void TryLoad_MissingUsageRemainsNull()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(
            new SessionDocument
            {
                Id = "dddd",
                Workspace = "/tmp/one",
                Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "hi" }]
            });

        Assert.True(store.TryLoad("dddd", out var loaded));
        Assert.Null(loaded.Usage);
        Assert.Equal(0, loaded.UserTurns);
    }

    [Fact]
    public void List_FiltersWorkspaceAndSortsNewestFirst()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(
            new SessionDocument
            {
                Id = "older",
                Workspace = "/tmp/one",
                PlanMode = true,
                UserTurns = 2,
                Items =
                [
                    new SessionItemDocument
                    {
                        Kind = "message",
                        Role = "user",
                        Text = "first\nrequest"
                    }
                ]
            });
        Thread.Sleep(20);
        store.Save(
            new SessionDocument
            {
                Id = "newer",
                Workspace = "/tmp/one",
                Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "new" }]
            });
        store.Save(
            new SessionDocument
            {
                Id = "other",
                Workspace = "/tmp/two",
                Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "other" }]
            });

        var sessions = store.List("/tmp/one");

        Assert.Equal(["newer", "older"], sessions.Select(session => session.Id));
        Assert.Equal("first request", sessions[1].Preview);
        Assert.True(sessions[1].PlanMode);
        Assert.Equal(2, sessions[1].UserTurns);
    }

    [Fact]
    public void List_SkipsEmptyAndMalformedDocuments()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(new SessionDocument { Id = "empty", Workspace = "/tmp/one" });
        home.Home.EnsureCreated();
        File.WriteAllText(Path.Combine(home.Home.SessionsDirectory, "bad.json"), "{");

        Assert.Empty(store.List());
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    [InlineData(12001)]
    public void TryLoad_ReadsJsonWithByteOrderMark(int codePage)
    {
        using var home = new TemporaryHome();
        home.Home.EnsureCreated();
        File.WriteAllText(
            Path.Combine(home.Home.SessionsDirectory, "encoded.json"),
            """{"id":"encoded","workspace":"/tmp/one","attachments":[],"items":[{"kind":"message","role":"user","text":"café"}]}""",
            Encoding.GetEncoding(codePage));

        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        Assert.True(store.TryLoad("encoded", out var document));
        Assert.Equal("café", Assert.Single(document.Items).Text);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    public void TryLoad_RejectsPathTraversal(string id)
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));

        Assert.False(store.TryLoad(id, out _));
    }

    [Fact]
    public void SessionConverter_CopiesJsonToSqliteAndBackWithoutChangingTimestamps()
    {
        using var home = new TemporaryHome();
        var json = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json));
        json.Save(new SessionDocument
        {
            Id = "convert-me",
            Workspace = "/tmp/session-converter",
            Items =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = "hello" },
                new SessionItemDocument { Kind = "tool_call", CallId = "call-1", Name = "read", Arguments = "{}", InputKind = "json" }
            ],
            Archive =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = "hello" },
                new SessionItemDocument { Kind = "tool_call", CallId = "call-1", Name = "read", Arguments = "{}", InputKind = "json" }
            ]
        });
        Assert.True(json.TryLoad("convert-me", out var original));

        var progress = new List<SessionConversionProgress>();
        var toSqlite = SessionConverter.Convert(
            home.Home,
            SessionStorageKind.Json,
            SessionStorageKind.Sqlite,
            reportProgress: progress.Add);

        Assert.Equal(1, toSqlite.Converted);
        Assert.Equal(1, progress[^1].Completed);
        Assert.Equal(1, progress[^1].Total);
        Assert.Null(progress[^1].CurrentSessionId);
        Assert.Empty(toSqlite.Errors);
        var sqlite = new SessionStore(home.Home);
        Assert.True(sqlite.TryLoad("convert-me", out var relational));
        Assert.Equal(original.CreatedUtc, relational.CreatedUtc);
        Assert.Equal(original.UpdatedUtc, relational.UpdatedUtc);
        Assert.Equal("hello", relational.Items[0].Text);
        Assert.Equal("read", relational.Archive![1].Name);

        var toJson = SessionConverter.Convert(home.Home, SessionStorageKind.Sqlite, SessionStorageKind.Json);

        Assert.Equal(0, toJson.Converted);
        Assert.Equal(1, toJson.Skipped);
        Assert.True(json.TryLoad("convert-me", out var unchanged));
        Assert.Equal(original.UpdatedUtc, unchanged.UpdatedUtc);
    }

    [Fact]
    public void SearchAllBackends_UsesNewestDuplicateAndMergesLists()
    {
        using var home = new TemporaryHome();
        var older = new SessionDocument
        {
            Id = "same-id",
            Workspace = "/tmp",
            CreatedUtc = DateTimeOffset.Parse("2025-01-01T00:00:00Z"),
            UpdatedUtc = DateTimeOffset.Parse("2025-01-02T00:00:00Z"),
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "SQLite copy" }]
        };
        var newer = new SessionDocument
        {
            Id = "same-id",
            Workspace = older.Workspace,
            CreatedUtc = older.CreatedUtc,
            UpdatedUtc = DateTimeOffset.Parse("2025-01-03T00:00:00Z"),
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "JSON copy" }]
        };
        new SessionStore(home.Home).SavePreservingTimestamps(older);
        new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json)).SavePreservingTimestamps(newer);
        var jsonOnly = new SessionDocument
        {
            Id = "json-only",
            Workspace = "/tmp",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "Other backend" }]
        };
        new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Json)).Save(jsonOnly);

        var search = new SessionStore(home.Home, new SessionStorageOptions(SessionStorageKind.Sqlite, true));

        Assert.True(search.TryLoad("same-id", out var selected));
        Assert.Equal("JSON copy", selected.Items[0].Text);
        Assert.Contains(search.List("/tmp"), summary => summary.Id == "json-only");
        Assert.True(search.TrySummarize("same-id", out var summary));
        Assert.Equal("JSON copy", summary.Preview);
    }

    [Fact]
    public void SqliteListPreview_FallsBackToLiveItemsWhenArchiveHasNoUserMessage()
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home);
        store.Save(new SessionDocument
        {
            Id = "archive-without-user",
            Workspace = "/tmp",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "live request" }],
            Archive = [new SessionItemDocument { Kind = "message", Role = "assistant", Text = "archived reply" }]
        });

        var summary = Assert.Single(store.List("/tmp"));

        Assert.Equal("live request", summary.Preview);
    }
}
