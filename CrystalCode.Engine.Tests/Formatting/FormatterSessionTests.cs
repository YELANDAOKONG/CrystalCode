using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Tests.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Formatting;

public sealed class FormatterSessionTests
{
    [Theory]
    [InlineData("", FormatterArguments.Action.Show)]
    [InlineData("on", FormatterArguments.Action.On)]
    [InlineData("OFF", FormatterArguments.Action.Off)]
    [InlineData("enable prettier", FormatterArguments.Action.EnableEntry)]
    [InlineData("disable prettier", FormatterArguments.Action.DisableEntry)]
    [InlineData("scope workspace", FormatterArguments.Action.Scope)]
    [InlineData("scope ALL", FormatterArguments.Action.Scope)]
    [InlineData("endings formatter", FormatterArguments.Action.LineEndings)]
    [InlineData("failures on", FormatterArguments.Action.Failures)]
    public void Arguments_ParseEveryForm(string text, FormatterArguments.Action expected)
    {
        Assert.True(FormatterArguments.TryParse(text, out var action, out _, out _));
        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData("loud")]
    [InlineData("on now")]
    [InlineData("enable")]
    [InlineData("enable bad name")]
    [InlineData("scope nearby")]
    [InlineData("endings crlf")]
    [InlineData("failures maybe")]
    public void Arguments_RejectEverythingElse(string text)
    {
        Assert.False(FormatterArguments.TryParse(text, out _, out _, out var error));
        Assert.Equal(FormatterArguments.Usage, error);
    }

    [Fact]
    public async Task Show_ListsEntriesWithoutTheirCommand()
    {
        using var headless = Create(Settings(enabled: true));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/formatters", CancellationToken.None);

        var shown = headless.Observer.Events.OfType<NoteWritten>().Last().Text;
        Assert.StartsWith("Formatters  on\nScope  all\nLine endings  preserve\nReport failures  off", shown, StringComparison.Ordinal);
        Assert.Contains("  upper  command  .txt  not run", shown, StringComparison.Ordinal);
        Assert.Contains("  roslyn  plugin  no extensions  unavailable", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("tr a-z", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Subcommands_WriteConfigJson()
    {
        using var headless = Create(Settings(enabled: false));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/formatters on", CancellationToken.None);
        await headless.Session.SubmitAsync("/formatters scope workspace", CancellationToken.None);
        await headless.Session.SubmitAsync("/formatters endings formatter", CancellationToken.None);
        await headless.Session.SubmitAsync("/formatters failures on", CancellationToken.None);
        await headless.Session.SubmitAsync("/formatters disable UPPER", CancellationToken.None);

        var saved = Read(headless);
        Assert.True(saved.GetProperty("enabled").GetBoolean());
        Assert.Equal("workspace", saved.GetProperty("scope").GetString());
        Assert.Equal("formatter", saved.GetProperty("lineEndings").GetString());
        Assert.True(saved.GetProperty("reportFailures").GetBoolean());
        var upper = saved.GetProperty("entries").GetProperty("upper");
        Assert.False(upper.GetProperty("enabled").GetBoolean());
        Assert.Equal("/bin/sh", upper.GetProperty("command")[0].GetString());
        Assert.Equal(
            ["upper", "roslyn"],
            saved.GetProperty("entries").EnumerateObject().Select(static property => property.Name));

        await headless.Session.SubmitAsync("/formatters enable upper", CancellationToken.None);
        Assert.False(Read(headless).GetProperty("entries").GetProperty("upper").TryGetProperty("enabled", out _));
    }

    [Fact]
    public async Task On_NeedsAtLeastOneEntry()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/formatters on", CancellationToken.None);

        Assert.Contains(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text.Contains("formatter.entries", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnknownEntryAndBadUsageAreErrors()
    {
        using var headless = Create(Settings(enabled: true));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/formatters disable ghost", CancellationToken.None);
        await headless.Session.SubmitAsync("/formatters loud", CancellationToken.None);

        var errors = headless.Observer.Events.OfType<ErrorWritten>().Select(static error => error.Text).ToArray();
        Assert.Equal("No formatter entry is named 'ghost'. Entries are written in config.json.", errors[0]);
        Assert.Equal(FormatterArguments.Usage, errors[1]);
    }

    [Fact]
    public async Task EditTurn_FormatsThroughTheSessionAndHonorsALaterSwitch()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var client = new ScriptedStreamingClient(
            EditRound("c1", "hello", "world"),
            TextRound("done"),
            EditRound("c2", "WORLD", "again"),
            TextRound("done"));
        using var headless = new HeadlessSession(
            client,
            settings: HeadlessSession.ScriptedSettings()
                .WithApproval(ApprovalMode.Full)
                .WithWorkspaceTrust(false)
                .WithFormatter(Settings(enabled: true)));
        await headless.Session.StartAsync(CancellationToken.None);
        var path = Path.Combine(headless.WorkspacePath, "a.txt");
        File.WriteAllText(path, "hello\n");

        await headless.RunTurnAsync("edit it");
        Assert.Equal("WORLD\n", File.ReadAllText(path));
        var first = ToolText(headless);
        Assert.StartsWith("Edited a.txt.\nFormatted with upper.", first, StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/formatters off", CancellationToken.None);
        await headless.RunTurnAsync("edit it again");
        Assert.Equal("again\n", File.ReadAllText(path));
        Assert.StartsWith("Edited a.txt.\nChanged lines:", ToolText(headless), StringComparison.Ordinal);
    }

    private static string ToolText(HeadlessSession headless) =>
        headless.Observer.Events.OfType<ToolResultsReceived>().Last().Results.Single().Text;

    private static ChatStreamEvent[] EditRound(string callId, string oldText, string newText) =>
    [
        new ChatToolCallDelta(
            0,
            0,
            callId,
            "edit",
            JsonSerializer.Serialize(new { path = "a.txt", old_string = oldText, new_string = newText }),
            ToolInputKind.Json),
        new ChatCandidateCompleted(0, FinishReason.ToolCalls)
    ];

    private static ChatStreamEvent[] TextRound(string text) =>
    [
        new ChatTextDelta(0, 0, ChatRole.Assistant, text),
        new ChatCandidateCompleted(0, FinishReason.Stop)
    ];

    private static FormatterSettings Settings(bool enabled) =>
        new(
            enabled,
            FormatterScope.All,
            FormatterLineEndings.Preserve,
            false,
            [
                new FormatterEntry(
                    "upper",
                    ["/bin/sh", "-c", "tr a-z A-Z < \"$1\" > \"$1.tmp\" && mv \"$1.tmp\" \"$1\"", "sh", "$FILE"],
                    null,
                    [".txt"],
                    null,
                    null,
                    true),
                new FormatterEntry("roslyn", null, "roslyn", null, null, null, true)
            ]);

    private static HeadlessSession Create(FormatterSettings settings) =>
        new(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithFormatter(settings));

    private static JsonElement Read(HeadlessSession headless)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(headless.Home.ConfigPath));
        return document.RootElement.GetProperty("formatter").Clone();
    }
}
