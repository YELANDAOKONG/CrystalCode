using System.Text.Json;

using Crystal.Media;
using Crystal.Multimodal;
using Microsoft.Data.Sqlite;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Home;

public sealed class SessionStoreAttachmentTests
{
    private static readonly byte[] Png =
        [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4];

    [Fact]
    public void Save_StoresImageOutsideSessionJsonAndRestoresIt()
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(CreateSession());

        using var saved = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(root.Home.SessionsDirectory, "image-session.json")));
        var image = saved.RootElement.GetProperty("attachments")[0];
        Assert.Equal("image", image.GetProperty("kind").GetString());
        Assert.False(image.TryGetProperty("data", out _));
        var hash = image.GetProperty("contentHash").GetString();
        Assert.NotNull(hash);
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(root.Home.MediaDirectory, hash)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(root.Home.MediaDirectory, hash)));
        }

        Assert.True(store.TryLoad("image-session", out var loaded));
        Assert.Equal(Png, store.ReadAttachments(loaded.Attachments).Images[1].Data?.ToArray());
        Assert.Equal(2, store.ReadAttachments(loaded.Attachments).Images.Count);
    }

    [Fact]
    public void MissingImage_DoesNotPreventSessionLoadOrEraseReferenceOnSave()
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(CreateSession());
        Assert.True(store.TryLoad("image-session", out var original));
        var hash = original.Attachments[0].ContentHash;
        Assert.NotNull(hash);
        File.Delete(Path.Combine(root.Home.MediaDirectory, hash));

        Assert.True(store.TryLoad("image-session", out var loaded));
        Assert.True(SessionResume.TryLoad(
            store,
            "/tmp/workspace",
            "image-session",
            out _,
            out _));
        Assert.Single(store.ReadAttachments(loaded.Attachments).Images);
        store.Save(loaded);
        Assert.True(store.TryLoad("image-session", out var saved));
        Assert.Equal(hash, saved.Attachments[0].ContentHash);
        Assert.Null(saved.Attachments[0].Data);
    }

    [Fact]
    public void TruncatedImage_DoesNotPreventSessionLoad()
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        store.Save(CreateSession());
        Assert.True(store.TryLoad("image-session", out var original));
        var hash = original.Attachments[0].ContentHash;
        Assert.NotNull(hash);
        File.WriteAllBytes(Path.Combine(root.Home.MediaDirectory, hash), Png[..8]);

        Assert.True(store.TryLoad("image-session", out var loaded));
        Assert.Single(store.ReadAttachments(loaded.Attachments).Images);
        Assert.Equal(2, loaded.Attachments.Count);

        store.Save(CreateSession());
        Assert.Equal(Png, File.ReadAllBytes(Path.Combine(root.Home.MediaDirectory, hash)));
    }

    [Fact]
    public void InlineDataImage_IsReadableAndMovesToBinaryStoreOnSave()
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));
        root.Home.EnsureCreated();
        var inlineSession = CreateSession();
        File.WriteAllText(
            Path.Combine(root.Home.SessionsDirectory, "image-session.json"),
            JsonSerializer.Serialize(inlineSession, HomeJson.Options));

        Assert.True(store.TryLoad("image-session", out var loaded));
        Assert.Equal(Png, store.ReadAttachments(loaded.Attachments).Images[1].Data?.ToArray());
        store.Save(loaded);
        Assert.True(store.TryLoad("image-session", out var saved));
        Assert.Null(saved.Attachments[0].Data);
        Assert.NotNull(saved.Attachments[0].ContentHash);
        Assert.Equal(Png, store.ReadAttachments(saved.Attachments).Images[1].Data?.ToArray());
    }

    [Fact]
    public void OversizedSource_IsRejectedBeforeMediaStoreIsCreated()
    {
        using var root = new TemporaryHome();
        Directory.CreateDirectory(root.Root);
        var path = Path.Combine(root.Root, "huge.png");
        using (var stream = File.Create(path))
        {
            stream.SetLength(ImageAttachment.MaximumBytes + 1L);
        }

        Assert.Throws<InvalidDataException>(() => ImageAttachment.Load(path, 1));
        Assert.False(Directory.Exists(root.Home.MediaDirectory));
    }

    [Fact]
    public void InvalidImageData_IsRejectedBeforeMediaStoreIsCreated()
    {
        using var root = new TemporaryHome();
        var store = new AttachmentBlobStore(root.Home);

        Assert.Throws<InvalidDataException>(() => store.Store(ResourceKind.Image, Png, "image/jpeg"));
        Assert.False(Directory.Exists(root.Home.MediaDirectory));
    }

    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void LargeDocument_RestoresFromTheSessionMediaStore(SessionStorageKind backend)
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(backend));
        var document = CreateSession();
        var bytes = new byte[ResourceKinds.MaximumAttachmentBytes + 1];
        "%PDF-1.7"u8.CopyTo(bytes);
        bytes[^1] = 1;
        document.Attachments.Add(new()
        {
            Kind = ResourceKind.Document, Number = 1, MimeType = "application/pdf", FileName = "large.pdf", Data = bytes
        });
        store.Save(document);

        Assert.True(store.TryLoad(document.Id!, out var loaded));
        var saved = loaded.Attachments[^1];
        Assert.Null(saved.Data);
        Assert.NotNull(saved.ContentHash);
        var resource = Assert.IsType<FileContent>(store.ReadAttachments(loaded.Attachments).Resources[(ResourceKind.Document, 1)]);
        Assert.Equal("large.pdf", resource.File.FileName);
        Assert.True(bytes.AsSpan().SequenceEqual(Assert.IsType<InlineMediaSource>(resource.File.Source).Data.Span));
    }

    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void Attachments_ShareTheBlobStoreAndKeepDamagedReferences(SessionStorageKind backend)
    {
        using var root = new TemporaryHome();
        var store = new SessionStore(root.Home, new SessionStorageOptions(backend));
        var document = CreateSession();
        document.Attachments.AddRange(
        [
            new() { Kind = ResourceKind.Audio, Number = 1, MimeType = "audio/wav", Data = "RIFF0000WAVE"u8.ToArray() },
            new() { Kind = ResourceKind.Video, Number = 2, MimeType = "video/mp4", Data = "0000ftypisom"u8.ToArray() },
            new() { Kind = ResourceKind.Document, Number = 3, MimeType = "text/plain", Data = "hello"u8.ToArray(), FileName = "资料 100%.txt" },
            new() { Kind = ResourceKind.Document, Number = 4, MimeType = "text/plain", Data = "hello"u8.ToArray(), FileName = "copy.txt" }
        ]);
        store.Save(document);

        Assert.True(store.TryLoad(document.Id!, out var loaded));
        Assert.All(loaded.Attachments, row => Assert.Null(row.Data));
        Assert.Equal(4, Directory.GetFiles(root.Home.MediaDirectory).Length);
        Assert.Equal(loaded.Attachments[^2].ContentHash, loaded.Attachments[^1].ContentHash);
        var resources = store.ReadAttachments(loaded.Attachments).Resources;
        Assert.IsType<AudioContent>(resources[(ResourceKind.Audio, 1)]);
        Assert.IsType<VideoContent>(resources[(ResourceKind.Video, 2)]);
        var file = Assert.IsType<FileContent>(resources[(ResourceKind.Document, 3)]).File;
        Assert.Equal("资料 100%.txt", file.FileName);
        Assert.Equal("hello"u8.ToArray(), Assert.IsType<InlineMediaSource>(file.Source).Data.ToArray());
        Assert.Equal(Png, store.ReadAttachments(loaded.Attachments).Images[1].Data?.ToArray());
        if (backend == SessionStorageKind.Sqlite)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(root.Root, "sessions.db"),
                Mode = SqliteOpenMode.ReadOnly
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT Kind, FileName, Uri FROM Attachments WHERE MimeType = 'text/plain' AND Number = 3";
            using var row = command.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal("document", row.GetString(0));
            Assert.Equal("资料 100%.txt", row.GetString(1));
            Assert.True(row.IsDBNull(2));
        }

        var hash = loaded.Attachments[^1].ContentHash!;
        File.WriteAllBytes(Path.Combine(root.Home.MediaDirectory, hash), "changed"u8.ToArray());
        Assert.Equal(2, store.ReadAttachments(loaded.Attachments).Resources.Count);
        store.Save(loaded);
        Assert.True(store.TryLoad(document.Id!, out var saved));
        Assert.Equal(hash, saved.Attachments[^1].ContentHash);
    }

    [Fact]
    public void TryLoad_RejectsLegacyJsonRatherThanDroppingItsAttachments()
    {
        using var root = new TemporaryHome();
        root.Home.EnsureCreated();
        var path = Path.Combine(root.Home.SessionsDirectory, "legacy.json");
        const string legacy = """
            {"id":"legacy","workspace":"/tmp/workspace","items":[],"images":[{"number":1,"mimeType":"image/png"}]}
            """;
        File.WriteAllText(path, legacy);
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));

        Assert.False(store.TryLoad("legacy", out _));
        Assert.Equal(legacy, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("""{"number":1,"mimeType":"image/png"}""")]
    [InlineData("""{"kind":"unknown","number":1,"mimeType":"image/png"}""")]
    [InlineData("""{"kind":0,"number":1,"mimeType":"image/png"}""")]
    public void TryLoad_RequiresAnExplicitKnownAttachmentKind(string row)
    {
        using var root = new TemporaryHome();
        root.Home.EnsureCreated();
        const string id = "invalid-kind";
        var path = Path.Combine(root.Home.SessionsDirectory, id + ".json");
        File.WriteAllText(path, $$"""
            {"id":"{{id}}","items":[],"attachments":[{{row}}]}
            """);
        var store = new SessionStore(root.Home, new SessionStorageOptions(SessionStorageKind.Json));

        Assert.False(store.TryLoad(id, out _));
    }

    [Fact]
    public void ReadAttachments_NeverSubstitutesAMimeInferredKind()
    {
        using var root = new TemporaryHome();
        var blobs = new AttachmentBlobStore(root.Home);
        var hash = blobs.Store(ResourceKind.Image, Png, "image/png");
        var attachments = new SessionAttachmentDocument[]
        {
            new() { Kind = ResourceKind.Image, Number = 1, MimeType = "image/png", ContentHash = hash },
            new() { Kind = ResourceKind.Document, Number = 2, MimeType = "image/png", ContentHash = hash },
            new() { Kind = ResourceKind.Document, Number = 3, MimeType = "image/png", Data = Png },
            new() { Kind = ResourceKind.Document, Number = 4, MimeType = "application/x-unknown", Data = "%PDF-1.7"u8.ToArray() },
            new() { Kind = ResourceKind.Document, Number = 5, MimeType = "image/png", Uri = "https://example.test/image.png" },
            new() { Kind = ResourceKind.Image, Number = 6, MimeType = "application/x-unknown", Uri = "https://example.test/x" }
        };

        var (images, resources) = SessionMapper.ReadAttachments(attachments, blobs);

        Assert.Equal(1, Assert.Single(images).Key);
        Assert.Empty(resources);
    }

    private static SessionDocument CreateSession() => new()
    {
        Id = "image-session",
        Workspace = "/tmp/workspace",
        Items =
        [
            new SessionItemDocument
            {
                Kind = "message",
                Role = "user",
                Text = "Look at [Image #1] and [Image #2]"
            }
        ],
        Attachments =
        [
            new SessionAttachmentDocument { Kind = ResourceKind.Image, Number = 1, MimeType = "image/png", Data = Png },
            new SessionAttachmentDocument
            {
                Kind = ResourceKind.Image,
                Number = 2,
                MimeType = "image/webp",
                Uri = "https://example.test/image.webp"
            }
        ]
    };
}
