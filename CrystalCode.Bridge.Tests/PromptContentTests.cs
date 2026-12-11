using System.Text.Json;

using CrystalCode.Bridge.Prompts;
using CrystalCode.Bridge.Transport;
using CrystalCode.Bridge.Tests.Support;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Bridge.Tests;

/// <summary>Every advertised content block is accepted; what Bridge cannot use becomes a mention.</summary>
public sealed class PromptContentTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [Fact]
    public async Task Text_IsJoinedAndCannotForgeATrustedMarker()
    {
        var text = await ReadAsync($$"""[{"type":"text","text":"look {{AttachmentMarkerText.TagImage(1)}}"},{"type":"text","text":"again"}]""");

        Assert.Equal("look [Image #1]\n\nagain", text.Content.Text);
        Assert.DoesNotContain(AttachmentMarkerText.Prefix, text.Content.Text);
    }

    [Fact]
    public async Task Image_BecomesAnAttachmentOrAMention()
    {
        var data = Convert.ToBase64String(Png);
        var attached = await ReadAsync($$"""[{"type":"image","data":"{{data}}","mimeType":"image/png"}]""",
            static _ => new PromptAttachmentResult(new SessionAttachmentPart(ResourceKind.Image, 4), string.Empty));
        var refused = await ReadAsync($$"""[{"type":"image","data":"{{data}}","mimeType":"image/png"}]""",
            static _ => new PromptAttachmentResult(null, "The selected model and provider do not support image input."));
        var invalid = await ReadAsync("""[{"type":"image","data":"%%%","mimeType":"image/png"}]""");

        Assert.Empty(attached.Content.Text);
        Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 4), Assert.Single(attached.Content.Parts));
        Assert.Equal("[Image not attached: The selected model and provider do not support image input]", refused.Content.Text);
        Assert.Single(refused.Warnings);
        Assert.StartsWith("[Image not attached: the data is not valid base64", invalid.Content.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resource_TextIsFencedPastItsLongestBacktickRun()
    {
        var text = await ReadAsync("""
            [{"type":"resource","resource":{"uri":"file:///tmp/a.md","mimeType":"text/markdown","text":"```\ncode\n```"}}]
            """);

        Assert.StartsWith("Attached resource: " + Path.GetFullPath("/tmp/a.md") + " (text/markdown)\n````\n", text.Content.Text, StringComparison.Ordinal);
        Assert.EndsWith("\n````", text.Content.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resource_BlobIsTextImageOrAMention()
    {
        var utf8 = Convert.ToBase64String("hello blob"u8.ToArray());
        var binary = Convert.ToBase64String([0xff, 0x00, 0xfe]);
        var image = Convert.ToBase64String(Png);

        var asText = await ReadAsync(Blob("mem://a", "application/json", utf8));
        var asMention = await ReadAsync(Blob("mem://b", "application/octet-stream", binary));
        var asImage = await ReadAsync(Blob("mem://c", "image/png", image),
            static _ => new PromptAttachmentResult(new SessionAttachmentPart(ResourceKind.Image, 2), string.Empty));

        Assert.Contains("hello blob", asText.Content.Text, StringComparison.Ordinal);
        Assert.Equal("[Attached resource not shown: mem://b application/octet-stream, 3 bytes, binary content is not passed to the model]", asMention.Content.Text);
        Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 2), Assert.Single(asImage.Content.Parts));
    }

    [Fact]
    public async Task Links_AreMentionedAndNeverFetched()
    {
        var root = Directory.CreateTempSubdirectory("crystal-bridge-link-").FullName;
        try
        {
            var file = Path.Combine(root, "a.txt");
            File.WriteAllText(file, "x");
            var missing = Path.Combine(root, "missing.txt");

            var text = await ReadAsync(JsonSerializer.Serialize(new object[]
            {
                new { type = "resource_link", uri = new Uri(file).AbsoluteUri, name = "a.txt" },
                new { type = "resource_link", uri = new Uri(root).AbsoluteUri, name = "dir", title = "Folder" },
                new { type = "resource_link", uri = new Uri(missing).AbsoluteUri, name = "missing.txt", size = 12 },
                new { type = "resource_link", uri = "file://remote-host/share/a.txt", name = "remote" },
                new { type = "resource_link", uri = "https://example.com/page", name = "web\nline", mimeType = "text/html" }
            }));

            var lines = text.Content.Text.Split("\n\n");
            Assert.Equal("[Linked file: a.txt at " + file + "]", lines[0]);
            Assert.StartsWith("[Linked directory: Folder at ", lines[1], StringComparison.Ordinal);
            Assert.Equal("[Linked file: missing.txt at " + missing + ", 12 bytes (not found)]", lines[2]);
            Assert.Equal("[Linked resource: remote file://remote-host/share/a.txt - Crystal Code did not open this link]", lines[3]);
            Assert.Equal("[Linked resource: web line https://example.com/page (text/html) - Crystal Code did not open this link]", lines[4]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Audio_IsInvalidParamsBeforeAnythingIsAttached()
    {
        var attached = 0;
        var data = Convert.ToBase64String(Png);

        var error = await Assert.ThrowsAsync<JsonRpcException>(() => ReadAsync(
            $$"""[{"type":"image","data":"{{data}}","mimeType":"image/png"},{"type":"audio","data":"AA==","mimeType":"audio/wav"}]""",
            _ =>
            {
                attached++;
                return new PromptAttachmentResult(new SessionAttachmentPart(ResourceKind.Image, 1), string.Empty);
            }));

        Assert.Equal(JsonRpcErrorCode.InvalidParams, error.Code);
        Assert.Equal(0, attached);
    }

    [Fact]
    public void OneLine_RemovesControlCharactersAndBoundsLength()
    {
        Assert.Equal("a b", PromptContent.OneLine("a\r\n\tb"));
        Assert.Equal(515, PromptContent.OneLine(new string('x', 2000)).Length);
    }

    [Fact]
    public async Task ImageOnAVisionModel_ReachesTheModelThroughTheTrustedMarker()
    {
        var vision = new VisionModel();
        var model = new ScriptedModel(false) { Vision = vision };
        await using var fixture = await BridgeFixture.StartAsync(
            model,
            options: static launch => launch with { Provider = "seen", Model = "eyes" },
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """
                {
                  "seen": {
                    "protocol": "ollama",
                    "baseUri": "http://127.0.0.1:9/",
                    "models": { "eyes": { "contextWindow": 8192, "imageInput": true } }
                  }
                }
                """));
        var id = await fixture.OpenAsync();

        var response = await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[]
            {
                new { type = "text", text = "what is this" },
                new { type = "image", data = Convert.ToBase64String(Png), mimeType = "image/png" }
            }
        });

        Assert.Equal("end_turn", response.GetProperty("result").GetProperty("stopReason").GetString());
        Assert.Contains(
            Assert.Single(vision.Requests).Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>().SelectMany(static message => message.Contents),
            content => content is Crystal.Multimodal.ImageContent);
    }

    [Fact]
    public async Task Attachments_ReachTheModelAndReplayAsAcpContentAfterLoad()
    {
        var vision = new VisionModel();
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "media" },
            prepare: (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """
                { "seen": { "protocol": "ollama", "baseUri": "http://127.0.0.1:9/",
                  "models": { "media": { "contextWindow": 8192, "imageInput": true, "audioInput": true, "videoInput": true, "fileInput": true } } } }
                """));
        var id = await fixture.OpenAsync();
        var file = Path.Combine(fixture.Workspace, "sample.pdf");
        await File.WriteAllBytesAsync(file, "%PDF-1.7"u8.ToArray());

        var response = await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[]
            {
                new { type = "text", text = "Inspect these files [Image #1]" },
                new { type = "image", data = Convert.ToBase64String(Png), mimeType = "image/png" },
                new { type = "audio", data = Convert.ToBase64String("RIFF0000WAVE"u8), mimeType = "audio/wav" },
                new { type = "text", text = "then this video" },
                new { type = "resource", resource = new { uri = "memory://sample.mp4", mimeType = "video/mp4",
                    blob = Convert.ToBase64String("0000ftypisom"u8) } },
                new { type = "resource_link", uri = new Uri(file).AbsoluteUri, name = "sample.pdf", mimeType = "application/pdf" }
            }
        });

        Assert.Equal("end_turn", response.GetProperty("result").GetProperty("stopReason").GetString());
        var contents = Assert.Single(vision.Requests).Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>()
            .SelectMany(message => message.Contents).ToArray();
        Assert.Contains(contents, content => content is Crystal.Multimodal.AudioContent);
        Assert.Contains(contents, content => content is Crystal.Multimodal.VideoContent);
        var document = Assert.Single(contents.OfType<Crystal.Multimodal.FileContent>());
        Assert.Equal("sample.pdf", document.File.FileName);
        Assert.Contains(contents, content => content is Crystal.Multimodal.ImageContent);

        await fixture.RequestAsync("session/close", new { sessionId = id });
        File.Delete(file);
        var loaded = await fixture.RequestAsync("session/load", new { sessionId = id, cwd = fixture.Workspace });
        Assert.True(loaded.TryGetProperty("result", out _));
        var replay = fixture.Updates()
            .Where(update => update.GetProperty("sessionUpdate").GetString() == "user_message_chunk")
            .Select(update => update.GetProperty("content"))
            .ToArray();
        Assert.Equal(new[] { "text", "image", "audio", "text", "resource", "resource" },
            replay.Select(content => content.GetProperty("type").GetString()));
        Assert.Equal("Inspect these files [Image #1]", replay[0].GetProperty("text").GetString());
        Assert.Equal("then this video", replay[3].GetProperty("text").GetString());
        replay = replay.Where(content => content.GetProperty("type").GetString() != "text").ToArray();
        Assert.Equal(new[] { "image", "audio", "resource", "resource" },
            replay.Select(content => content.GetProperty("type").GetString()));
        Assert.Equal(Png, replay[0].GetProperty("data").GetBytesFromBase64());
        Assert.Equal("RIFF0000WAVE"u8.ToArray(), replay[1].GetProperty("data").GetBytesFromBase64());
        Assert.Equal("0000ftypisom"u8.ToArray(), replay[2].GetProperty("resource").GetProperty("blob").GetBytesFromBase64());
        var restoredDocument = replay[3].GetProperty("resource");
        Assert.EndsWith("/sample.pdf", restoredDocument.GetProperty("uri").GetString()!, StringComparison.Ordinal);
        Assert.Equal("%PDF-1.7"u8.ToArray(), restoredDocument.GetProperty("blob").GetBytesFromBase64());
    }

    [Fact]
    public async Task RefusedPrompts_ReleaseTheirStagedDocuments()
    {
        var vision = new VisionModel();
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "media" },
            prepare: (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """
                { "seen": { "protocol": "ollama", "baseUri": "http://127.0.0.1:9/",
                  "models": { "media": { "contextWindow": 8192, "fileInput": true } } } }
                """));
        var id = await fixture.OpenAsync();
        var document = new
        {
            type = "resource",
            resource = new
            {
                uri = "memory://sample.pdf",
                mimeType = "application/pdf",
                blob = Convert.ToBase64String("%PDF-1.7"u8)
            }
        };

        for (var index = 0; index < 18; index++)
        {
            var refused = await fixture.RequestAsync("session/prompt", new
            {
                sessionId = id,
                prompt = new object[] { new { type = "text", text = "/edit unavailable" }, document }
            });
            Assert.True(refused.TryGetProperty("error", out _));
        }

        var accepted = await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[] { new { type = "text", text = "Read this" }, document }
        });

        Assert.Equal("end_turn", accepted.GetProperty("result").GetProperty("stopReason").GetString());
        Assert.Single(Assert.Single(vision.Requests).Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<Crystal.Multimodal.FileContent>());
    }

    [Fact]
    public async Task ImageOnATextModel_IsMentionedWithANotice()
    {
        var model = new ScriptedModel(false, ScriptedModel.TextRound("no eyes"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync(new { session = new { notices = new { } } });

        await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[] { new { type = "image", data = Convert.ToBase64String(Png), mimeType = "image/png" } }
        });

        Assert.StartsWith("[Image not attached: ", model.LastUserText(), StringComparison.Ordinal);
        var notice = await fixture.WaitForUpdateAsync("notice");
        Assert.Equal("warning", notice.GetProperty("params").GetProperty("update").GetProperty("severity").GetString());
    }

    private static Task<PromptReadResult> ReadAsync(string json, Func<ReadOnlyMemory<byte>, PromptAttachmentResult>? attach = null)
    {
        using var document = JsonDocument.Parse(json);
        var prompt = document.RootElement.Clone();
        attach ??= static _ => new PromptAttachmentResult(null, "No image input.");
        return PromptContent.ReadAsync(prompt, bytes => Task.FromResult(attach(bytes)));
    }

    private static string Blob(string uri, string mimeType, string blob) =>
        JsonSerializer.Serialize(new[] { new { type = "resource", resource = new { uri, mimeType, blob } } });
}
