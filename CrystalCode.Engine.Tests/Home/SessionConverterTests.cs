using System.Text.Json;

using Microsoft.Data.Sqlite;
using Xunit;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Tests.Home;

public sealed class SessionConverterTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4];

    [Fact]
    public void Convert_RejectsJsonWhoseNameDiffersFromItsId()
    {
        using var root = new TemporaryHome();
        root.Home.EnsureCreated();
        var sqlite = new SessionStore(root.Home);
        sqlite.Save(CreateSession("existing", "original"));
        WriteJson(root.Home, "renamed", CreateSession("existing", "replacement"));
        WriteJson(root.Home, "valid", CreateSession("valid", "other"));

        var result = SessionConverter.Convert(root.Home, SessionStorageKind.Json, SessionStorageKind.Sqlite);

        Assert.Equal(1, result.Converted);
        Assert.Equal(0, result.Skipped);
        Assert.Contains("does not match", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.True(sqlite.TryLoad("existing", out var original));
        Assert.Equal("original", original.Items[0].Text);
        Assert.True(sqlite.Exists("valid"));
        Assert.False(sqlite.Exists("renamed"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Convert_RetriesSessionsLockedInEitherHome(bool lockSource)
    {
        using var source = new TemporaryHome();
        using var destination = new TemporaryHome();
        var json = new SessionStore(source.Home, new SessionStorageOptions(SessionStorageKind.Json));
        var sqlite = new SessionStore(destination.Home);
        json.Save(CreateSession("busy", "source"));
        var lockStore = lockSource ? json : sqlite;
        Assert.True(lockStore.TryLock("busy", out var held));
        using (held)
        {
            var result = SessionConverter.Convert(
                source.Home, SessionStorageKind.Json, destination.Home, SessionStorageKind.Sqlite,
                new SessionConversionOptions(Overwrite: true));

            Assert.Equal(["busy"], result.OccupiedIds);
            Assert.Equal(0, result.Converted);
            Assert.Empty(result.Errors);
            Assert.False(File.Exists(Path.Combine(destination.Root, "sessions.db")));
        }

        var retry = SessionConverter.Convert(
            source.Home, SessionStorageKind.Json, destination.Home, SessionStorageKind.Sqlite,
            new SessionConversionOptions());
        Assert.Equal(1, retry.Converted);
    }

    [Fact]
    public void Convert_CopiesParentAndChildMediaAcrossHomesAndPreviewsWithoutWriting()
    {
        using var source = new TemporaryHome();
        using var destination = new TemporaryHome();
        var json = new SessionStore(source.Home, new SessionStorageOptions(SessionStorageKind.Json));
        var original = CreateSession("parent", "live");
        original.ReasoningStats = new SessionReasoningStats(ReportedTokens: 13);
        original.Archive = [new SessionItemDocument { Kind = "message", Role = "user", Text = "history" }];
        original.Items[0].Content =
        [
            new SessionContentPartDocument { Text = "before" },
            new SessionContentPartDocument { AttachmentKind = ResourceKind.Image, AttachmentNumber = 1 }
        ];
        var image = new SessionAttachmentDocument { Kind = ResourceKind.Image, Number = 1, MimeType = "image/png", Data = Png };
        original.Attachments.Add(image);
        original.Children.Add(new ChildSessionDocument
        {
            Id = "child",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "child live" }],
            Archive = [new SessionItemDocument { Kind = "message", Role = "user", Text = "child history" }],
            Attachments =
            [
                image with { Number = 2 },
                new SessionAttachmentDocument
                {
                    Kind = ResourceKind.Image, Number = 3, MimeType = "image/png", Uri = "https://example.com/image.png"
                }
            ]
        });
        json.Save(original);
        json.Save(CreateSession("unselected", "other"));

        var preview = SessionConverter.Convert(
            source.Home, SessionStorageKind.Json, destination.Home, SessionStorageKind.Sqlite,
            new SessionConversionOptions(original.Id, DryRun: true));

        Assert.Equal(1, preview.WouldConvert);
        Assert.Equal(0, preview.Converted);
        Assert.Empty(preview.Errors);
        Assert.False(Directory.Exists(destination.Root));
        Assert.False(File.Exists(Path.Combine(source.Home.SessionsDirectory, "parent.lock")));

        var result = SessionConverter.Convert(
            source.Home, SessionStorageKind.Json, destination.Home, SessionStorageKind.Sqlite,
            new SessionConversionOptions(original.Id));

        Assert.Equal(1, result.Converted);
        Assert.Empty(result.Errors);
        var sqlite = new SessionStore(destination.Home);
        Assert.False(sqlite.Exists("unselected"));
        Assert.True(sqlite.TryLoad("parent", out var copied));
        Assert.Equal(original.UpdatedUtc, copied.UpdatedUtc);
        Assert.Equal(original.ReasoningStats, copied.ReasoningStats);
        Assert.Equal("history", Assert.Single(copied.Archive!).Text);
        Assert.Equal(1, copied.Items[0].Content![1].AttachmentNumber);
        Assert.Equal(Png, sqlite.ReadAttachments(copied.Attachments).Images[1].Data?.ToArray());
        var child = Assert.Single(copied.Children);
        Assert.Equal("child history", Assert.Single(child.Archive).Text);
        Assert.Equal(Png, sqlite.ReadAttachments(child.Attachments).Images[2].Data?.ToArray());
        Assert.Equal("https://example.com/image.png", child.Attachments[1].Uri);
        Assert.Single(Directory.GetFiles(destination.Home.MediaDirectory));
    }

    [Fact]
    public void Convert_ReportsInvalidInlineAndMissingChildMediaAndContinues()
    {
        using var root = new TemporaryHome();
        root.Home.EnsureCreated();
        var invalid = CreateSession("bad-inline", "invalid");
        var attachment = new SessionAttachmentDocument
        {
            Kind = ResourceKind.Image, Number = 1, MimeType = "image/png", Data = [1, 2, 3]
        };
        invalid.Attachments.Add(attachment);
        WriteJson(root.Home, invalid.Id!, invalid);
        var missing = CreateSession("missing-child", "invalid");
        missing.Children.Add(new ChildSessionDocument
        {
            Id = "child", Attachments = [attachment with { Data = null, ContentHash = new string('0', 64) }]
        });
        WriteJson(root.Home, missing.Id!, missing);
        WriteJson(root.Home, "valid", CreateSession("valid", "valid"));

        var result = SessionConverter.Convert(root.Home, SessionStorageKind.Json, SessionStorageKind.Sqlite);

        Assert.Equal(1, result.Converted);
        Assert.Collection(result.Errors,
            error => Assert.Contains("bad-inline: Parent session image attachment 1 has invalid inline data.", error),
            error => Assert.Contains("missing-child: Child session 1 image attachment 1 has missing or invalid media.", error));
        Assert.Equal(["valid"], new SessionStore(root.Home).ListIds());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Convert_ReadsEarlierSchemasWithoutUpgradingTheSource(int version)
    {
        using var root = new TemporaryHome();
        var sqlite = new SessionStore(root.Home);
        sqlite.Save(CreateSession("legacy", "preserved"));
        var database = Path.Combine(root.Root, "sessions.db");
        if (version == 3)
        {
            ExecuteSql(database, "DROP TABLE TranscriptContentParts;");
        }

        if (version < 5)
        {
            ExecuteSql(database, "DROP TABLE ReasoningTotals;");
        }

        if (version < 6)
        {
            ExecuteSql(database, "ALTER TABLE Sessions DROP COLUMN Source; ALTER TABLE Sessions DROP COLUMN Category;");
        }
        if (version < 7)
        {
            ExecuteSql(database, "DROP TABLE SessionMetrics;");
        }
        ExecuteSql(database, $"DROP TABLE Activities; PRAGMA user_version = {version};");

        var result = SessionConverter.Convert(root.Home, SessionStorageKind.Sqlite, SessionStorageKind.Json);

        Assert.Equal(1, result.Converted);
        Assert.Empty(result.Errors);
        Assert.Equal((long)version, ExecuteSql(database, "PRAGMA user_version;"));
        Assert.Equal(version < 6 ? 0L : 1L, ExecuteSql(database, "SELECT COUNT(*) FROM pragma_table_info('Sessions') WHERE name = 'Source';"));
        Assert.Equal(version < 7 ? 0L : 1L, ExecuteSql(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'SessionMetrics';"));
        Assert.Equal(0L, ExecuteSql(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'Activities';"));
        var json = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        Assert.True(json.TryLoad("legacy", out var copied));
        Assert.Equal("preserved", copied.Items[0].Text);
    }

    [Fact]
    public void Convert_ReportsAbsentSqliteSourceWithoutCreatingIt()
    {
        using var root = new TemporaryHome();
        var result = SessionConverter.Convert(root.Home, SessionStorageKind.Sqlite, SessionStorageKind.Json);

        Assert.Equal(0, result.Converted);
        Assert.Contains("does not exist", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.False(Directory.Exists(root.Root));
    }

    [Fact]
    public void Convert_OverwriteRejectsADestinationJsonFileWithADifferentId()
    {
        using var root = new TemporaryHome();
        new SessionStore(root.Home).Save(CreateSession("session", "source"));
        WriteJson(root.Home, "session", CreateSession("other", "destination"));
        var path = Path.Combine(root.Home.SessionsDirectory, "session.json");
        var original = File.ReadAllText(path);

        var result = SessionConverter.Convert(root.Home, SessionStorageKind.Sqlite, SessionStorageKind.Json, overwrite: true);

        Assert.Equal(0, result.Converted);
        Assert.Contains("different session id", Assert.Single(result.Errors), StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void Convert_RequiresExplicitOverwriteAcrossHomes(SessionStorageKind kind)
    {
        using var source = new TemporaryHome();
        using var destination = new TemporaryHome();
        var sourceStore = new SessionStore(source.Home, new SessionStorageOptions(kind));
        var destinationStore = new SessionStore(destination.Home, new SessionStorageOptions(kind));
        sourceStore.Save(CreateSession("conflict", "source"));
        destinationStore.Save(CreateSession("conflict", "destination"));

        var copied = SessionConverter.Convert(
            source.Home, kind, destination.Home, kind, new SessionConversionOptions());

        Assert.Equal(1, copied.Skipped);
        Assert.Empty(copied.Errors);
        Assert.True(destinationStore.TryLoad("conflict", out var existing));
        Assert.Equal("destination", existing.Items[0].Text);

        var overwritten = SessionConverter.Convert(
            source.Home, kind, destination.Home, kind, new SessionConversionOptions(Overwrite: true));

        Assert.Equal(1, overwritten.Converted);
        Assert.Empty(overwritten.Errors);
        Assert.True(destinationStore.TryLoad("conflict", out var replacement));
        Assert.Equal("source", replacement.Items[0].Text);
    }

    [Fact]
    public void Convert_CancellationReportsCommittedWorkAndSupportsRetry()
    {
        using var root = new TemporaryHome();
        using var cancellation = new CancellationTokenSource();
        var json = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        json.Save(CreateSession("a", "first"));
        json.Save(CreateSession("b", "second"));

        var interrupted = SessionConverter.Convert(
            root.Home, SessionStorageKind.Json, SessionStorageKind.Sqlite,
            reportProgress: progress =>
            {
                if (progress.Completed == 1)
                {
                    cancellation.Cancel();
                }
            },
            cancellationToken: cancellation.Token);

        Assert.True(interrupted.Cancelled);
        Assert.Equal(1, interrupted.Converted);
        var retry = SessionConverter.Convert(root.Home, SessionStorageKind.Json, SessionStorageKind.Sqlite);
        Assert.Equal(1, retry.Skipped);
        Assert.Equal(1, retry.Converted);
    }

    private static SessionDocument CreateSession(string id, string text) => new()
    {
        Id = id,
        Workspace = Path.GetTempPath(),
        Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = text }]
    };

    private static void WriteJson(CrystalHome home, string fileId, SessionDocument document) =>
        File.WriteAllText(Path.Combine(home.SessionsDirectory, fileId + ".json"), JsonSerializer.Serialize(document, HomeJson.Options));

    private static object? ExecuteSql(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
