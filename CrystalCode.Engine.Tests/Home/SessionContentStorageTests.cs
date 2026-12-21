using Microsoft.Data.Sqlite;
using Xunit;

using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Tests.Home;

public sealed class SessionContentStorageTests
{
    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void SaveAndLoad_PreservesLiteralTextAndOrderedParts(SessionStorageKind storage)
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(storage));
        var content = new SessionContent(
            [
                new SessionTextPart(AttachmentMarkerText.TagImage(9)),
                new SessionAttachmentPart(ResourceKind.Document, 1),
                new SessionTextPart("end")
            ]);
        var items = TranscriptCodec.Write([content.ToMessage(ChatRole.User)]);
        store.Save(new SessionDocument { Id = "structured", Items = items, Archive = items });

        Assert.True(store.TryLoad("structured", out var saved));
        var live = Assert.Single(saved.Items);
        Assert.Null(live.Text);
        Assert.Equal(3, live.Content?.Count);
        var read = Assert.IsType<ChatMessage>(Assert.Single(TranscriptCodec.Read(saved.Archive!)));
        Assert.Equal<SessionContentPart>(content.Parts, SessionContent.FromMessage(read).Parts);
    }

    [Fact]
    public void Load_SchemaThreeRetainsItsSavedReferenceAtTheOriginalPosition()
    {
        using var source = new TemporaryHome();
        using var target = new TemporaryHome();
        target.Home.EnsureCreated();
        var store = new SessionStore(source.Home);
        var legacy = $"literal [Image #1] before {AttachmentMarkerText.TagImage(1)} after";
        store.Save(new SessionDocument
        {
            Id = "legacy",
            AttachmentMarkersTagged = true,
            Items = [new() { Kind = "message", Role = "user", Text = legacy }],
            Attachments =
            [
                new()
                {
                    Kind = ResourceKind.Image, Number = 1, MimeType = "image/webp", Uri = "https://example.test/image.webp"
                }
            ]
        });

        using (var original = new SqliteConnection($"Data Source={Path.Combine(source.Root, "sessions.db")};Pooling=False"))
        using (var copy = new SqliteConnection($"Data Source={Path.Combine(target.Root, "sessions.db")};Pooling=False"))
        {
            original.Open();
            copy.Open();
            original.BackupDatabase(copy);
            using var command = copy.CreateCommand();
            command.CommandText = """
                ALTER TABLE Sessions DROP COLUMN Source;
                ALTER TABLE Sessions DROP COLUMN Category;
                DROP TABLE "Activities";
                DROP TABLE "SessionMetrics";
                DROP TABLE "ReasoningTotals";
                DROP TABLE "TranscriptContentParts";
                PRAGMA user_version = 3;
                """;
            command.ExecuteNonQuery();
        }

        var upgraded = new SessionStore(target.Home);
        Assert.True(upgraded.TryLoad("legacy", out var saved));
        var attachment = Assert.Single(saved.Attachments);
        Assert.Equal("https://example.test/image.webp", attachment.Uri);
        var message = Assert.IsType<ChatMessage>(Assert.Single(TranscriptCodec.Read(saved.Items)));
        Assert.Equal<SessionContentPart>(
            [
                new SessionTextPart("literal [Image #1] before "),
                new SessionAttachmentPart(ResourceKind.Image, 1),
                new SessionTextPart(" after")
            ],
            SessionContent.FromMessage(message).Parts);

        saved.Items = TranscriptCodec.Write([message]);
        saved.ReasoningStats = new SessionReasoningStats(ReportedTokens: 7);
        upgraded.Save(saved);
        Assert.True(upgraded.TryLoad("legacy", out var rewritten));
        Assert.Null(Assert.Single(rewritten.Items).Text);
        Assert.Equal(3, Assert.Single(rewritten.Items).Content?.Count);
        Assert.Equal(7, rewritten.ReasoningStats?.ReportedTokens);
    }
}
