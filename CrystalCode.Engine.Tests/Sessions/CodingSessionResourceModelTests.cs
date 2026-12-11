using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Transcripts;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CodingSessionResourceModelTests
{
    [Fact]
    public async Task ViewImage_SharesTheResourceCatalogAndRemainsInTheConversation()
    {
        var client = new ViewingClient("view_image", "sample.png",
            [ContentModality.Image, ContentModality.Audio, ContentModality.Video, ContentModality.File]);
        using var headless = new HeadlessSession(new ScriptedStreamingClient(),
            settings: Settings().WithSelection(new ProviderName("scripted"), "multimodal"), images: client);
        File.WriteAllBytes(Path.Combine(headless.WorkspacePath, "sample.png"),
            [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("Inspect the image.");

        Assert.Equal(["view_image", "view_audio", "view_video", "view_document"], client.Requests[0].Tools
            .Select(definition => definition.Name).Where(name => name.StartsWith("view_", StringComparison.Ordinal)));
        Assert.Contains(Assert.Single(client.Requests[1].Items.OfType<MultimodalToolResult>()).Contents,
            part => part is ImageContent);
        Assert.NotNull(Assert.Single(headless.ReadSaved().Attachments).ContentHash);

        await headless.RunTurnAsync("Keep looking at the same image.");
        Assert.Contains(Assert.Single(client.Requests[2].Items.OfType<MultimodalToolResult>()).Contents,
            part => part is ImageContent);
    }

    [Fact]
    public async Task StructuredFollowUp_RetainsOrderThroughQueueRetractionAndPersistence()
    {
        var client = new ViewingClient("view_image", "sample.png",
            [ContentModality.Image, ContentModality.Audio, ContentModality.File]);
        using var headless = new HeadlessSession(new ScriptedStreamingClient(),
            settings: Settings().WithSelection(new ProviderName("scripted"), "multimodal"), images: client);
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        File.WriteAllBytes(Path.Combine(headless.WorkspacePath, "sample.png"), png);
        var session = headless.Session;
        await session.StartAsync(CancellationToken.None);
        await session.SubmitAsync("first turn", CancellationToken.None);

        SessionContent prompt;
        using (session.BeginOrigin("owner"))
        {
            Assert.True(session.TryAttachResource(ResourceKind.Audio, "RIFF0000WAVE"u8.ToArray(), null, out var audio, out _));
            Assert.True(session.TryAttachResource(ResourceKind.Document, "%PDF-1.7"u8.ToArray(), "sample.pdf", out var document, out _));
            prompt = new SessionContent(
                [
                    new SessionTextPart("before [Image #1] "),
                    new SessionAttachmentPart(ResourceKind.Audio, audio.Number),
                    new SessionTextPart(" between "),
                    new SessionAttachmentPart(ResourceKind.Document, document.Number),
                    new SessionTextPart(" after")
                ]);
        }

        using (session.BeginOrigin("other"))
        {
            await session.SubmitAsync(prompt, CancellationToken.None);
            Assert.Contains("unavailable", LastError(headless), StringComparison.Ordinal);
            Assert.False(session.TryRetractQueuedContent(out _, out _));
        }

        using (session.BeginOrigin("owner"))
        {
            await session.SubmitAsync(prompt, CancellationToken.None);
            Assert.True(session.TryRetractQueuedContent(out var recalled, out var origin));
            Assert.Equal("owner", origin);
            Assert.NotNull(recalled);
            Assert.Equal<SessionContentPart>(prompt.Parts, recalled.Parts);
            await session.SubmitAsync(recalled, CancellationToken.None);
        }

        while (session.TurnTask is { } turn)
        {
            await turn;
            await session.CompleteTurnAsync(CancellationToken.None);
        }

        var saved = headless.ReadSaved();
        var stored = Assert.Single(saved.Archive!, item => item.Role == "user" && item.Content is not null);
        Assert.Null(stored.Text);
        var restored = Assert.IsType<ChatMessage>(Assert.Single(TranscriptCodec.Read([stored])));
        Assert.Equal(prompt.Text, restored.Text);
        Assert.Equal<SessionContentPart>(prompt.Parts, SessionContent.FromMessage(restored).Parts);
        Assert.Equal(
            [typeof(TextContent), typeof(AudioContent), typeof(TextContent), typeof(FileContent), typeof(TextContent)],
            client.Requests.Last().Items.OfType<MultimodalMessage>().Last(message => message.Role == MultimodalChatRole.User)
                .Contents.Select(part => part.GetType()));
    }

    [Theory]
    [InlineData("ears", "audio", "sample.wav", "RIFF0000WAVE", "audio/wav")]
    [InlineData("reel", "video", "sample.mp4", "0000ftypisom", "video/mp4")]
    [InlineData("pages", "document", "sample.pdf", "%PDF-1.7", "application/pdf")]
    public async Task ViewResource_DeliversTheFileToTheCurrentModel(string model, string kind, string file, string payload, string mime)
    {
        var provider = new ProviderName("scripted");
        var tool = "view_" + kind;
        var client = new ViewingClient(tool, file, [ContentModality.Image, ContentModality.Audio, ContentModality.Video, ContentModality.File]);
        using var headless = new HeadlessSession(new ScriptedStreamingClient(),
            settings: Settings().WithSelection(provider, model), images: client);
        var bytes = Encoding.UTF8.GetBytes(payload);
        File.WriteAllBytes(Path.Combine(headless.WorkspacePath, file), bytes);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync($"/describe {kind} model scripted {model}", CancellationToken.None);

        await headless.RunTurnAsync("Inspect the file.");

        Assert.Equal([tool], client.Requests[0].Tools.Select(definition => definition.Name)
            .Where(name => name.StartsWith("view_", StringComparison.Ordinal)));
        Assert.Contains(client.Requests[0].Tools, definition => definition.Name == "describe_" + kind);
        Assert.False(headless.Session.TryAttachImage(new byte[] { 1 }, out _, out var error));
        Assert.Contains("do not support image input", error, StringComparison.Ordinal);
        var result = Assert.Single(client.Requests[1].Items.OfType<MultimodalToolResult>());
        Assert.Equal(MultimodalToolResultStatus.Success, result.Status);
        var content = Assert.Single(result.Contents, part => part is not TextContent);
        var (source, mimeType) = content switch
        {
            AudioContent audio => (audio.Audio.Source, audio.Audio.MimeType),
            VideoContent video => (video.Video.Source, video.Video.MimeType),
            FileContent document => (document.File.Source, document.File.MimeType),
            _ => throw new InvalidOperationException("Expected a media tool result.")
        };
        Assert.Equal(mime, mimeType.Value);
        Assert.Equal(bytes, Assert.IsType<InlineMediaSource>(source).Data.ToArray());
        if (content is FileContent documentContent)
        {
            Assert.Equal(file, documentContent.File.FileName);
        }

        await headless.RunTurnAsync("Continue.");
        Assert.All(Assert.Single(client.Requests[2].Items.OfType<MultimodalToolResult>()).Contents,
            part => Assert.IsType<TextContent>(part));
        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
    }

    [Fact]
    public async Task ViewResource_RequiresAdapterSupportForTheDeclaredModality()
    {
        var text = new ScriptedStreamingClient(Text("done"));
        var client = new ViewingClient("view_audio", "sample.wav", [ContentModality.Video]);
        using var headless = new HeadlessSession(text,
            settings: Settings().WithSelection(new ProviderName("scripted"), "ears"), images: client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("Inspect the file.");

        Assert.Empty(client.Requests);
        Assert.DoesNotContain(text.LastRequest!.Tools, definition => definition.Name.StartsWith("view_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChildViewResource_UsesTheChildModelAndReadOnlyToolCeiling()
    {
        var settings = Settings().WithAgents(new AgentSettings
        {
            Enabled = true,
            Explore = new AgentModelSettings { Provider = "scripted", Model = "pages" }
        });
        var text = new ScriptedStreamingClient(
            [new ChatToolCallDelta(0, 0, "child", "task",
                """{"agent":"explore","label":"look","prompt":"Inspect sample.pdf"}""", ToolInputKind.Json),
                new ChatCandidateCompleted(0, FinishReason.ToolCalls)],
            Text("parent"));
        var client = new ViewingClient("view_document", "sample.pdf", [ContentModality.File]);
        using var headless = new HeadlessSession(text, settings: settings, images: client);
        File.WriteAllBytes(Path.Combine(headless.WorkspacePath, "sample.pdf"), "%PDF-1.7"u8.ToArray());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("Delegate the inspection.");

        var child = Assert.Single(headless.ReadSaved().Children);
        Assert.Equal("completed", child.Status);
        Assert.Contains("view_document", child.Tools);
        Assert.DoesNotContain(client.Requests[0].Tools, definition => definition.Name == "write");
        Assert.DoesNotContain(text.LastRequest!.Tools, definition => definition.Name == "view_document");
        Assert.Contains(Assert.Single(client.Requests[1].Items.OfType<MultimodalToolResult>()).Contents,
            part => part is FileContent);
    }

    [Theory]
    [InlineData(".ssh/private.txt")]
    [InlineData("invalid.pdf")]
    public async Task ViewDocument_DoesNotSendBlockedOrInvalidFiles(string path)
    {
        var client = new ViewingClient("view_document", path, [ContentModality.File]);
        using var headless = new HeadlessSession(new ScriptedStreamingClient(),
            settings: Settings().WithSelection(new ProviderName("scripted"), "pages"), images: client);
        var file = Path.Combine(headless.WorkspacePath, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, path == "invalid.pdf" ? [0, 1, 2] : "Private content"u8.ToArray());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("Inspect the file.");

        var result = Assert.Single(client.Requests[1].Items.OfType<MultimodalToolResult>());
        Assert.Equal(MultimodalToolResultStatus.Failure, result.Status);
        Assert.IsType<TextContent>(Assert.Single(result.Contents));
    }

    [Fact]
    public async Task DescribeImage_UsesTheConfiguredSideModelAndPromptOverrides()
    {
        var model = new ScriptedStreamingClient(
            [new ChatToolCallDelta(0, 0, "describe", "describe_image",
                """{"path":"shot.png","question":"what color"}""", ToolInputKind.Json),
                new ChatCandidateCompleted(0, FinishReason.ToolCalls)],
            Text("Done."));
        var images = new ViewingClient("view_image", "shot.png", [ContentModality.Image]);
        using var headless = new HeadlessSession(model, settings: Settings(), images: images, prepare: (home, workspace) =>
        {
            Directory.CreateDirectory(home.PromptsDirectory);
            File.WriteAllText(Path.Combine(home.PromptsDirectory, "image.system.md"), "Describe with {{model}} in {{mode}}.");
            var projectPrompts = Path.Combine(workspace, ".crystal", "prompts");
            Directory.CreateDirectory(projectPrompts);
            File.WriteAllText(Path.Combine(projectPrompts, "image.user.md"), "Inspect. {{question}}");
            File.WriteAllBytes(Path.Combine(workspace, "shot.png"), [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        });
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("/describe image model scripted eyes", CancellationToken.None);

        await headless.RunTurnAsync("Inspect the image.");

        var side = Assert.Single(images.DescriptionRequests);
        Assert.Empty(side.Tools);
        var system = Assert.IsType<MultimodalMessage>(side.Items[0]);
        Assert.Equal("Describe with eyes in image.", Assert.IsType<TextContent>(Assert.Single(system.Contents)).Text);
        var user = Assert.IsType<MultimodalMessage>(side.Items[1]);
        Assert.Equal("Inspect. Question: what color", Assert.IsType<TextContent>(user.Contents[0]).Text);
        Assert.IsType<ImageContent>(user.Contents[1]);
        Assert.Empty(images.Requests);
        var result = Assert.Single(model.LastRequest!.Items.OfType<ToolResult>());
        Assert.Equal("Description.", result.Text);
        Assert.Equal(ToolResultStatus.Success, result.Status);
    }

    private sealed class ViewingClient(string tool, string path, IReadOnlyList<ContentModality> modalities)
        : IStreamingMultimodalChatClient
    {
        public MultimodalChatCapabilities Capabilities { get; } = new(
            [new MultimodalContentCapability(ContentModality.Text),
                .. modalities.Select(modality => new MultimodalContentCapability(modality, [MediaSourceKind.Inline]))],
            [new MultimodalContentCapability(ContentModality.Text)], supportsTools: true);

        public List<MultimodalChatRequest> Requests { get; } = [];

        public List<MultimodalChatRequest> DescriptionRequests { get; } = [];

        public Task<MultimodalChatResponse> CompleteAsync(MultimodalChatRequest request, CancellationToken cancellationToken = default)
        {
            DescriptionRequests.Add(request);
            return Task.FromResult(new MultimodalChatResponse(
                [new MultimodalChatCandidate(
                    [new MultimodalMessage(MultimodalChatRole.Assistant, [new TextContent("Description.")])],
                    FinishReason.Stop)]));
        }

        public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(MultimodalChatRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (Requests.Count == 1)
            {
                yield return new MultimodalToolCallDelta(0, 0, "view", tool, JsonSerializer.Serialize(new { path }), ToolInputKind.Json);
                yield return new MultimodalChatCandidateCompleted(0, FinishReason.ToolCalls);
                yield break;
            }

            yield return new MultimodalMessageStarted(0, 0, MultimodalChatRole.Assistant);
            yield return new MultimodalMessageTextDelta(0, 0, 0, "Done.");
            yield return new MultimodalChatCandidateCompleted(0, FinishReason.Stop);
        }
    }

    [Fact]
    public async Task DescribeImage_SetsTheModelAndRegistersTheToolOnlyWhileOn()
    {
        var model = new ScriptedStreamingClient(Text("one"), Text("two"), Text("three"));
        using var headless = new HeadlessSession(model, settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("first");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_image");

        await headless.Session.SubmitAsync("/describe image model scripted eyes", CancellationToken.None);
        Assert.Equal("Image model  On  scripted  eyes", LastNote(headless));
        var saved = Read(headless).ImageModel!;
        Assert.True(saved.Enabled);
        Assert.Equal("eyes", saved.Model);

        await headless.RunTurnAsync("second");
        Assert.Contains(model.LastRequest!.Tools, static tool => tool.Name == "describe_image");

        foreach (var command in new[]
                 {
                     "/describe image thinking high",
                     "/describe image tier priority",
                     "/describe image speed fast",
                     "/describe image context 200k"
                 })
        {
            await headless.Session.SubmitAsync(command, CancellationToken.None);
        }

        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
        saved = Read(headless).ImageModel!;
        Assert.Equal("high", saved.ThinkingEffort);
        Assert.Equal("priority", saved.ServiceTier);
        Assert.Equal("fast", saved.Speed);
        Assert.Equal(200_000, saved.ContextWindow);
        Assert.Equal(
            new SideModelChrome("scripted", "eyes", "Think High", "Tier Priority", "Speed Fast", "Context 200K"),
            headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Image);

        await headless.Session.SubmitAsync("/describe image off", CancellationToken.None);
        var off = Read(headless).ImageModel!;
        Assert.Null(off.Enabled);
        Assert.Equal("eyes", off.Model);
        Assert.Equal("priority", off.ServiceTier);
        Assert.Null(headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Image);

        await headless.RunTurnAsync("third");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_image");
    }

    [Fact]
    public async Task DescribeAudioVideoAndDocument_SaveTheSettingAndListEachModel()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/describe audio model scripted ears", CancellationToken.None);
        await headless.Session.SubmitAsync("/describe video model scripted reel", CancellationToken.None);
        await headless.Session.SubmitAsync("/describe video context", CancellationToken.None);
        await headless.Session.SubmitAsync("/describe document model scripted pages", CancellationToken.None);

        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
        var document = Read(headless);
        Assert.True(document.AudioModel!.Enabled);
        Assert.Equal("ears", document.AudioModel.Model);
        Assert.Equal("reel", document.VideoModel!.Model);
        Assert.Equal(200_000, document.VideoModel.ContextWindow);
        Assert.True(document.DocumentModel!.Enabled);
        Assert.Equal("pages", document.DocumentModel.Model);
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<NoteWritten>(),
            static note => note.Text.Contains("not connected", StringComparison.OrdinalIgnoreCase));

        headless.Observer.Clear();
        await headless.Session.SubmitAsync("/describe", CancellationToken.None);
        var notes = headless.Observer.Events.OfType<NoteWritten>().Select(static note => note.Text).ToArray();
        Assert.Equal(
            [
                "Image model  Off",
                "Audio model  On  scripted  ears",
                "Video model  On  scripted  reel  ·  Context 200K",
                "Document model  On  scripted  pages"
            ],
            notes);
    }

    [Fact]
    public async Task DescribeDocument_RegistersTheToolOnlyWhileOn()
    {
        var model = new ScriptedStreamingClient(Text("one"), Text("two"), Text("three"));
        using var headless = new HeadlessSession(model, settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("first");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_document");

        await headless.Session.SubmitAsync("/describe document model scripted pages", CancellationToken.None);
        Assert.Equal("Document model  On  scripted  pages", LastNote(headless));
        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());

        await headless.RunTurnAsync("second");
        Assert.Contains(model.LastRequest!.Tools, static tool => tool.Name == "describe_document");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_video");

        await headless.Session.SubmitAsync("/describe document off", CancellationToken.None);
        await headless.RunTurnAsync("third");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_document");
    }

    [Fact]
    public async Task DescribeAudio_RegistersTheToolOnlyWhileOn()
    {
        var model = new ScriptedStreamingClient(Text("one"), Text("two"), Text("three"));
        using var headless = new HeadlessSession(model, settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("first");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_audio");

        await headless.Session.SubmitAsync("/describe audio model scripted ears", CancellationToken.None);
        Assert.Equal("Audio model  On  scripted  ears", LastNote(headless));
        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());

        await headless.RunTurnAsync("second");
        Assert.Contains(model.LastRequest!.Tools, static tool => tool.Name == "describe_audio");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_video");

        await headless.Session.SubmitAsync("/describe audio off", CancellationToken.None);
        await headless.RunTurnAsync("third");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_audio");
    }

    [Fact]
    public async Task DescribeVideo_RegistersTheToolOnlyWhileOn()
    {
        var model = new ScriptedStreamingClient(Text("one"), Text("two"), Text("three"));
        using var headless = new HeadlessSession(model, settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("first");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_video");

        await headless.Session.SubmitAsync("/describe video model scripted reel", CancellationToken.None);
        Assert.Equal("Video model  On  scripted  reel", LastNote(headless));
        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());

        await headless.RunTurnAsync("second");
        Assert.Contains(model.LastRequest!.Tools, static tool => tool.Name == "describe_video");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_image");

        await headless.Session.SubmitAsync("/describe video off", CancellationToken.None);
        await headless.RunTurnAsync("third");
        Assert.DoesNotContain(model.LastRequest!.Tools, static tool => tool.Name == "describe_video");
    }

    [Fact]
    public async Task Describe_RejectsAModelWithoutThatInputAndAnUnknownForm()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/describe audio model scripted eyes", CancellationToken.None);
        Assert.Equal(
            "Audio model 'eyes' does not accept audio input. Set audioInput on that model in providers.json.",
            LastError(headless));

        await headless.Session.SubmitAsync("/describe video on", CancellationToken.None);
        Assert.Equal("Set the video model before turning it on.", LastError(headless));

        await headless.Session.SubmitAsync("/describe sound", CancellationToken.None);
        Assert.StartsWith("Use /describe <image|audio|video|document>", LastError(headless), StringComparison.Ordinal);
        Assert.False(File.Exists(headless.Home.ConfigPath) && Read(headless).AudioModel is not null);
    }

    [Fact]
    public async Task DescribeOptions_OfferOnlyModelsWithThatInput()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);

        var options = headless.Session.ListOptions();
        var audio = options.Single(static option => option.Id == "audio_model");

        Assert.Equal("unset", audio.Current);
        Assert.Equal("_crystal_describe", audio.Category);
        Assert.Equal(
            ["unset", "scripted/ears", "scripted/multimodal"],
            audio.Values.Select(static value => value.Value).Where(static value => !value.StartsWith("gemini/", StringComparison.Ordinal)));
        Assert.Equal(
            "/describe audio model --select scripted ears",
            audio.Values.Single(static value => value.Value == "scripted/ears").Command);
        Assert.DoesNotContain(options, static option => option.Id == "audio_context");

        await headless.Session.SubmitAsync("/describe image model scripted eyes", CancellationToken.None);
        Assert.Contains(headless.Session.ListOptions(), static option => option.Id == "image_tier");
    }

    private static HarnessSettings Settings()
    {
        var provider = new ProviderName("scripted");
        var definition = new ProviderDefinition(
            provider,
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>(StringComparer.Ordinal)
            {
                ["model"] = new(200_000),
                ["eyes"] = new(
                    200_000,
                    thinking: true,
                    thinkingEfforts: ["high"],
                    imageInput: true,
                    contextWindows: [100_000, 200_000],
                    serviceTiers: ["priority"],
                    speeds: ["fast"]),
                ["ears"] = new(200_000, audioInput: true),
                ["reel"] = new(200_000, videoInput: true, contextWindows: [100_000, 200_000]),
                ["pages"] = new(200_000, fileInput: true),
                ["multimodal"] = new(200_000, imageInput: true, audioInput: true, videoInput: true, fileInput: true)
            },
            requiresApiKey: false);
        return new HarnessSettings(
            provider,
            "model",
            ApprovalMode.Default,
            0.8,
            HostDefaults.CreateCatalog().Overlay([definition]));
    }

    private static IReadOnlyList<ChatStreamEvent> Text(string text) =>
    [
        new ChatTextDelta(0, 0, ChatRole.Assistant, text),
        new ChatUsageReceived(new TokenUsage(10, 2, 1)),
        new ChatCandidateCompleted(0, FinishReason.Stop)
    ];

    private static string LastNote(HeadlessSession headless) =>
        headless.Observer.Events.OfType<NoteWritten>().Last().Text;

    private static string LastError(HeadlessSession headless) =>
        headless.Observer.Events.OfType<ErrorWritten>().Last().Text;

    private static SettingsDocument Read(HeadlessSession headless)
    {
        var json = File.ReadAllText(headless.Home.ConfigPath);
        return JsonSerializer.Deserialize<SettingsDocument>(json, HomeJson.Options)
            ?? throw new InvalidOperationException("Settings file was empty.");
    }
}
