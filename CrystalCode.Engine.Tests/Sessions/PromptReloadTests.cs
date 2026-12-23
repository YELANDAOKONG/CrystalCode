using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Events;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PromptReloadTests
{
    private const string Enabled = """{"enabled":true}""";
    private const string Disabled = """{"enabled":false}""";

    [Theory]
    [InlineData("/promptset --reload")]
    [InlineData("/prompts --RELOAD")]
    [InlineData("/promptattach reload")]
    public async Task Reload_RefreshesBothCatalogsAndTheNextModelRequestWithoutSaving(string command)
    {
        var model = new ScriptedStreamingClient(TextRound("First answer."), TextRound("Second answer."));
        using var headless = new HeadlessSession(model, prepare: (home, _) =>
        {
            WritePrompt(Path.Combine(home.PromptSetsDirectory, "first"), "Original work.", Enabled);
            WritePrompt(Path.Combine(home.PromptAttachmentsDirectory, "rules"), "Home attachment.", Enabled);
        });
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("First request.");
        var original = model.LastRequest!;
        Assert.Contains("Original work.", SystemText(original));
        Assert.Contains("Home attachment.", SystemText(original));

        var firstManifest = Path.Combine(headless.Home.PromptSetsDirectory, "first", "prompt.json");
        await File.WriteAllTextAsync(firstManifest, Disabled);
        var nextManifest = WritePrompt(Path.Combine(headless.Home.PromptSetsDirectory, "next"), "New set work.", Enabled);
        var project = Path.Combine(headless.WorkspacePath, ".crystal");
        var attachmentManifest = WritePrompt(Path.Combine(project, "prompt-attachments", "rules"), "Workspace attachment.", Enabled);
        var overrides = Directory.CreateDirectory(Path.Combine(project, "prompts"));
        await File.WriteAllTextAsync(Path.Combine(overrides.FullName, "work.md"), "Direct override.");
        const string config = "{\n}\n";
        await File.WriteAllTextAsync(headless.Home.ConfigPath, config);

        headless.Observer.Clear();
        await headless.Session.SubmitAsync(command, CancellationToken.None);

        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
        Assert.Equal(1, model.RequestCount);
        Assert.Equal("next", Assert.Single(headless.Observer.Events.OfType<ChromeChanged>()).Chrome.PromptSet);
        var menu = Assert.Single(headless.Observer.Events.OfType<SlashCommandsChanged>()).Commands;
        Assert.Contains(menu.Single(item => item.Name == "promptset").ArgumentOptions, item => item.Name == "next");
        Assert.Equal(config, await File.ReadAllTextAsync(headless.Home.ConfigPath));
        Assert.Equal(Disabled, await File.ReadAllTextAsync(firstManifest));
        Assert.Equal(Enabled, await File.ReadAllTextAsync(nextManifest));
        Assert.Equal(Enabled, await File.ReadAllTextAsync(attachmentManifest));
        if (command.StartsWith("/promptattach", StringComparison.Ordinal))
        {
            var report = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document;
            Assert.Equal("Prompts reloaded.", Assert.Single(report.Blocks[0].Lines));
            Assert.Equal(["1", "rules", "Active", "Workspace"], Assert.Single(report.Blocks[2].Rows));
        }
        else
        {
            Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note => note.Text.StartsWith("Prompt Set: next", StringComparison.Ordinal));
        }

        await headless.RunTurnAsync("Second request.");
        var updated = model.LastRequest!;
        Assert.Contains("Direct override.", SystemText(updated));
        Assert.Contains("Workspace attachment.", SystemText(updated));
        Assert.DoesNotContain("Original work.", SystemText(updated));
        Assert.DoesNotContain("Home attachment.", SystemText(updated));
        Assert.Contains(updated.Items.OfType<ChatMessage>(), message => message.Role == ChatRole.Assistant && message.Text == "First answer.");
        Assert.Contains("Original work.", SystemText(original));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reload_HonorsForcedSetAndAttachmentSettings(bool attachmentsOn)
    {
        var model = new ScriptedStreamingClient(TextRound("Done."));
        var settings = HeadlessSession.ScriptedSettings()
            .WithPromptSetOverride("forced")
            .WithUsePromptAttachments(attachmentsOn)
            .WithPromptAttachments(attachmentsOn ? ["extra"] : []);
        using var headless = new HeadlessSession(model, settings: settings, prepare: (home, _) =>
        {
            WritePrompt(Path.Combine(home.PromptSetsDirectory, "forced"), "Old forced work.", Disabled);
            WritePrompt(Path.Combine(home.PromptSetsDirectory, "other"), "Other work.", Enabled);
            WritePrompt(Path.Combine(home.PromptAttachmentsDirectory, "extra"), "Old extra.", Disabled);
        });
        await headless.Session.StartAsync(CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(headless.Home.PromptSetsDirectory, "forced", "work.md"), "Updated forced work.");
        WritePrompt(Path.Combine(headless.Home.PromptAttachmentsDirectory, "extra"), "Updated extra.", attachmentsOn ? Disabled : Enabled);

        headless.Observer.Clear();
        await headless.Session.SubmitAsync("/promptset --reload", CancellationToken.None);
        await headless.Session.SubmitAsync("/promptattach reload", CancellationToken.None);
        await headless.RunTurnAsync("Check the effective prompts.");

        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
        var system = SystemText(model.LastRequest!);
        Assert.Contains("Updated forced work.", system);
        Assert.DoesNotContain("Other work.", system);
        Assert.Equal(attachmentsOn, system.Contains("Updated extra.", StringComparison.Ordinal));
        var report = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document;
        Assert.Equal(["Process", attachmentsOn ? "On" : "Off"], report.Blocks[1].Rows[0]);
        Assert.Equal(attachmentsOn ? "Forced" : "Inactive", Assert.Single(report.Blocks[2].Rows)[2]);
    }

    [Fact]
    public async Task SetSelection_BareReloadStillSelectsTheNamedSet()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), prepare: (home, _) =>
            WritePrompt(Path.Combine(home.PromptSetsDirectory, "reload"), "A named set.", Disabled));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/promptset reload", CancellationToken.None);

        Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note => note.Text == "Prompt set  reload");
        Assert.Contains("true", await File.ReadAllTextAsync(Path.Combine(headless.Home.PromptSetsDirectory, "reload", "prompt.json")));
    }

    [Theory]
    [InlineData("/promptset --reload")]
    [InlineData("/promptattach reload")]
    public async Task Reload_RefusesExtraArgumentsAndBusyInput(string command)
    {
        var client = new HeldStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        headless.Observer.Clear();
        await headless.Session.SubmitAsync(command + " extra", CancellationToken.None);
        Assert.Equal("Usage: " + command, Assert.Single(headless.Observer.Events.OfType<ErrorWritten>()).Text);

        await headless.Session.SubmitAsync("Hold the turn.", CancellationToken.None);
        try
        {
            await client.Entered.WaitAsync(TimeSpan.FromSeconds(10));
            await headless.Session.SubmitAsync(command, CancellationToken.None);
            await headless.Session.EnqueueAsync(command, CancellationToken.None);
            var busyErrors = headless.Observer.Events.OfType<ErrorWritten>().Skip(1).ToArray();
            Assert.Equal(2, busyErrors.Length);
            Assert.All(busyErrors, error => Assert.StartsWith("Finish the current turn", error.Text));
            Assert.Empty(headless.Observer.Events.OfType<SlashCommandsChanged>());
        }
        finally
        {
            headless.Session.TryInterrupt();
            await headless.Session.TurnTask!.WaitAsync(TimeSpan.FromSeconds(10));
            await headless.Session.CompleteTurnAsync(CancellationToken.None);
        }
    }

    private static string WritePrompt(string directory, string work, string manifest)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "work.md"), work);
        var path = Path.Combine(directory, "prompt.json");
        File.WriteAllText(path, manifest);
        return path;
    }

    private static string SystemText(ChatRequest request) =>
        Assert.IsType<string>(request.Items.OfType<ChatMessage>().First(message => message.Role == ChatRole.System).Text);

    private static ChatStreamEvent[] TextRound(string text) =>
        [new ChatTextDelta(0, 0, ChatRole.Assistant, text), new ChatCandidateCompleted(0, FinishReason.Stop)];
}
