using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class LaunchPromptOverrideTests
{
    [Fact]
    public async Task PromptSetSwitch_IsRefusedWhileTheLaunchFlagHolds()
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithPromptSetOverride("concise"),
            prepare: PrepareSets);
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/promptset other", CancellationToken.None);

        Assert.Equal(
            "Prompt set concise is forced for this process.",
            LastError(headless));
        Assert.Contains("\"enabled\": false", ReadManifest(headless, "promptsets", "other"), StringComparison.Ordinal);
        Assert.Contains("\"enabled\": false", ReadManifest(headless, "promptsets", "concise"), StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/promptset", CancellationToken.None);
        Assert.Contains("Prompt Set: concise", LastNote(headless), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PromptAttachmentChange_IsRefusedWhenTheLaunchSwitchIsOff()
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithUsePromptAttachments(false),
            prepare: PrepareAttachment);
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/promptattach enable alpha", CancellationToken.None);

        Assert.Equal("Prompt attachments are off for this process.", LastError(headless));
        Assert.Contains(
            "\"enabled\": false",
            ReadManifest(headless, "prompt-attachments", "alpha"),
            StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/promptattach", CancellationToken.None);
        var report = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document;
        Assert.Equal(["Process", "Off"], report.Blocks[0].Rows[0]);
        Assert.Equal(["-", "alpha", "Disabled", "Home"], Assert.Single(report.Blocks[1].Rows));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PromptStartupNotices_FollowSettingWithoutHidingResolutionNotes(bool showNotices)
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings()
                .WithPromptSetOverride("concise")
                .WithPromptAttachments(["alpha"])
                .WithShowPromptStartupNotices(showNotices),
            prepare: (home, workspace) =>
            {
                PrepareSets(home, workspace);
                PrepareAttachment(home, workspace);
            });

        await headless.Session.StartAsync(CancellationToken.None);

        var notes = headless.Observer.Events.OfType<NoteWritten>().Select(note => note.Text).ToArray();
        Assert.Equal(showNotices, notes.Contains("Prompt set  concise", StringComparer.Ordinal));
        Assert.Equal(showNotices, notes.Contains("Prompt attachments  alpha", StringComparer.Ordinal));
        Assert.Contains("Prompt attachment 'alpha' is forced for this process.", notes);
    }

    [Fact]
    public async Task PromptAttachmentChange_StillAppliesUnderAForcedPromptSet()
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithPromptSetOverride("concise"),
            prepare: (home, workspace) =>
            {
                PrepareSets(home, workspace);
                PrepareAttachment(home, workspace);
            });
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/promptattach enable alpha", CancellationToken.None);

        Assert.Contains(
            "\"enabled\": true",
            ReadManifest(headless, "prompt-attachments", "alpha"),
            StringComparison.Ordinal);
        await headless.Session.SubmitAsync("/promptset", CancellationToken.None);
        Assert.Contains("Prompt Set: concise", LastNote(headless), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ForcedPromptAttachment_RefusesChangesToThatNameOnly()
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithPromptAttachments(["alpha"]),
            prepare: PrepareTwoAttachments);
        await headless.Session.StartAsync(CancellationToken.None);

        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text.Contains("Prompt attachment 'alpha' is forced", StringComparison.Ordinal));

        await headless.Session.SubmitAsync("/promptattach disable alpha", CancellationToken.None);
        Assert.Equal("Prompt attachment 'alpha' is forced for this process.", LastError(headless));
        Assert.Contains(
            "\"enabled\": false",
            ReadManifest(headless, "prompt-attachments", "alpha"),
            StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/promptattach up alpha", CancellationToken.None);
        Assert.Equal("Prompt attachment 'alpha' is forced for this process.", LastError(headless));

        await headless.Session.SubmitAsync("/promptattach enable beta", CancellationToken.None);
        Assert.Contains(
            "\"enabled\": true",
            ReadManifest(headless, "prompt-attachments", "beta"),
            StringComparison.Ordinal);
        var changed = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document;
        Assert.Equal("Enabled 'beta'.", Assert.Single(changed.Blocks[0].Lines));
        Assert.Collection(changed.Blocks[2].Rows,
            row => Assert.Equal(["1", "beta", "Active", "Home"], row),
            row => Assert.Equal(["2", "alpha", "Forced", "Home"], row));

        await headless.Session.SubmitAsync("/promptattach", CancellationToken.None);
        var listed = headless.Observer.Events.OfType<DocumentWritten>().Last().Document;
        Assert.Equal(2, listed.Blocks.Count);
        Assert.Equal(["2", "alpha", "Forced", "Home"], listed.Blocks[1].Rows[1]);
    }

    [Fact]
    public async Task PromptAttachmentChanges_ReportTheUpdatedOrderAndState()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), prepare: PrepareTwoAttachments);
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/promptattach enable alpha", CancellationToken.None);
        await headless.Session.SubmitAsync("/promptattach enable beta", CancellationToken.None);
        await headless.Session.SubmitAsync("/promptattach up beta", CancellationToken.None);
        await headless.Session.SubmitAsync("/promptattach down beta", CancellationToken.None);
        await headless.Session.SubmitAsync("/promptattach disable alpha", CancellationToken.None);

        var reports = headless.Observer.Events.OfType<DocumentWritten>().Select(item => item.Document).ToArray();
        Assert.Equal(5, reports.Length);
        Assert.Equal("Moved 'beta' earlier.", Assert.Single(reports[2].Blocks[0].Lines));
        Assert.Equal(["beta", "alpha"], reports[2].Blocks[2].Rows.Select(row => row[1]));
        Assert.Equal("Moved 'beta' later.", Assert.Single(reports[3].Blocks[0].Lines));
        Assert.Equal(["alpha", "beta"], reports[3].Blocks[2].Rows.Select(row => row[1]));
        Assert.Equal("Disabled 'alpha'.", Assert.Single(reports[4].Blocks[0].Lines));
        Assert.Equal(["1", "beta", "Active", "Home"], reports[4].Blocks[2].Rows[0]);
        Assert.Equal(["-", "alpha", "Disabled", "Home"], reports[4].Blocks[2].Rows[1]);
    }

    private static void PrepareSets(CrystalHome home, string workspace)
    {
        _ = workspace;
        WriteSet(Path.Combine(home.PromptSetsDirectory, "concise"), "concise work");
        WriteSet(Path.Combine(home.PromptSetsDirectory, "other"), "other work");
    }

    private static void PrepareTwoAttachments(CrystalHome home, string workspace)
    {
        _ = workspace;
        WriteAttachment(home, "alpha");
        WriteAttachment(home, "beta");
    }

    private static void WriteAttachment(CrystalHome home, string name)
    {
        var directory = Path.Combine(home.PromptAttachmentsDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "work.md"), name.ToUpperInvariant());
        File.WriteAllText(
            Path.Combine(directory, "prompt.json"),
            "{\n  \"enabled\": false\n}\n");
    }

    private static void PrepareAttachment(CrystalHome home, string workspace)
    {
        _ = workspace;
        WriteAttachment(home, "alpha");
    }

    private static void WriteSet(string directory, string work)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "work.md"), work);
        File.WriteAllText(
            Path.Combine(directory, "prompt.json"),
            "{\n  \"enabled\": false\n}\n");
    }

    private static string ReadManifest(HeadlessSession headless, string folder, string name) =>
        File.ReadAllText(Path.Combine(headless.Home.Root, folder, name, "prompt.json"));

    private static string LastNote(HeadlessSession headless) =>
        headless.Observer.Events.OfType<NoteWritten>().Last().Text;

    private static string LastError(HeadlessSession headless) =>
        headless.Observer.Events.OfType<ErrorWritten>().Last().Text;
}
