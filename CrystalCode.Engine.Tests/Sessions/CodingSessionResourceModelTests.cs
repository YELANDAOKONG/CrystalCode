using System.Text.Json;

using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CodingSessionResourceModelTests
{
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
            ["unset", "scripted/ears"],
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
                ["pages"] = new(200_000, fileInput: true)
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
