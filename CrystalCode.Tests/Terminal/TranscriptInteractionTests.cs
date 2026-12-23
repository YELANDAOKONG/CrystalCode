using System.Text.Json;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Display.Paint;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Terminal;
using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class TranscriptInteractionTests
{
    private static async Task SelectResumeDensity(SessionRenderer renderer)
    {
        await Press(renderer, ConsoleKey.F4);
        for (var index = 0; index < 3; index++)
        {
            await Press(renderer, ConsoleKey.UpArrow);
        }
    }

    [Fact]
    public async Task LiveBash_SavesLowercaseModeAndNumericSettings()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            await Press(renderer, ConsoleKey.F4);
            for (var i = 0; i < 2; i++)
            {
                await Press(renderer, ConsoleKey.UpArrow);
                await Press(renderer, ConsoleKey.RightArrow);
            }
            await Press(renderer, ConsoleKey.Escape);
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            Assert.Equal("expanded", json.RootElement.GetProperty("bashPreview").GetString());
            Assert.Equal(10, json.RootElement.GetProperty("bashPreviewLines").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("bashRefreshMs", out _));
            using var restored = new SessionRenderer();
            restored.LoadLayout(root.FullName);
            restored.ReadBash = () => [new("call", false, "ready")];
            Assert.False(restored.BashFrameDue(0));
            Assert.True(restored.BashFrameDue(300));
            Assert.Contains("F2 Fold", restored.BashLines(80)[0].Plain);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void BashPreview_DelaysEachCallWithoutRestartingOnOutput()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        renderer.ReadBash = () => [new("short", false, ""), new("long", false, "first")];
        Assert.False(renderer.BashFrameDue(0));
        renderer.ReadBash = () => [new("long", false, "latest"), new("later", false, "")];
        renderer.InvalidateBash();
        Assert.False(renderer.BashFrameDue(150));
        Assert.False(renderer.BashFrameDue(299));
        Assert.Empty(renderer.BashLines(80));
        Assert.True(renderer.BashFrameDue(300));
        Assert.EndsWith("latest", Assert.Single(renderer.BashLines(80)).Plain);
        Assert.Contains("1/1", Assert.Single(renderer.BashLines(80)).Plain);
        Assert.True(renderer.BashFrameDue(450));
        Assert.Contains("1/2", Assert.Single(renderer.BashLines(80)).Plain);
    }

    [Fact]
    public async Task BashPreview_ExpandsCyclesAndSanitizes()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        renderer.ReadBash = () => [new("call", false, "first\n\u001b[31mlast"), new("task", true, "background"), new("second", false, "another call")];
        Assert.False(renderer.BashFrameDue(0));
        Assert.True(renderer.BashFrameDue(300));
        var compact = Assert.Single(renderer.BashLines(80)).Plain;
        Assert.Contains("F2 Expand", compact);
        Assert.EndsWith("last", compact);
        await Press(renderer, ConsoleKey.F2);
        var panel = renderer.BashLines(80);
        Assert.Equal(3, panel.Count);
        Assert.Contains("F2 Next", panel[0].Plain);
        Assert.All(panel, line => Assert.DoesNotContain("\u001b", line.Markup, StringComparison.Ordinal));
        await Press(renderer, ConsoleKey.F2);
        Assert.Contains("F2 Fold", renderer.BashLines(80)[0].Plain);
        Assert.Contains("another call", renderer.BashLines(80).Last().Plain);
        await Press(renderer, ConsoleKey.F2);
        Assert.Single(renderer.BashLines(80));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionGroupOrder_RestoresMovesAndResetsOnlyOrder(bool mouse)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "transcript.json");
            using var renderer = new SessionRenderer();
            await OpenOrder(renderer, configure: true);
            await Press(renderer, ConsoleKey.RightArrow);
            if (mouse)
            {
                // The first group is on terminal row four under the panel and group heading.
                foreach (var row in new[] { 5, 6 })
                {
                    var click = $"\u001b[<0;5;{row}M";
                    Assert.Null(await renderer.DispatchBurstAsync(
                        click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
                        _ => false, default, checkSize: false));
                }
            }
            else
            {
                await Press(renderer, ConsoleKey.Enter);
                await Press(renderer, ConsoleKey.DownArrow);
                await Press(renderer, ConsoleKey.Enter);
            }
            using var moved = JsonDocument.Parse(File.ReadAllText(path));
            var order = moved.RootElement.GetProperty("sessionSidebar").GetProperty("groupOrder");
            Assert.Equal("Context", order[0].GetString());
            Assert.Equal("Current session", order[2].GetString());

            using var restored = new SessionRenderer();
            await OpenOrder(restored, configure: false);
            await Press(restored, ConsoleKey.Escape);
            await Press(restored, ConsoleKey.DownArrow);
            await Press(restored, ConsoleKey.Spacebar);
            await Press(restored, ConsoleKey.UpArrow);
            await Press(restored, ConsoleKey.Enter);
            await Press(restored, ConsoleKey.UpArrow);
            await Press(restored, ConsoleKey.UpArrow);
            await Press(restored, ConsoleKey.Enter);
            using var reset = JsonDocument.Parse(File.ReadAllText(path));
            var options = reset.RootElement.GetProperty("sessionSidebar");
            Assert.Equal(JsonValueKind.Null, options.GetProperty("groupOrder").ValueKind);
            Assert.True(options.GetProperty("compact").GetBoolean());
            Assert.Equal("Custom", options.GetProperty("preset").GetString());
            Assert.Contains(options.GetProperty("customFields").EnumerateArray(), field => field.GetString() == "Context.Progress bar");
        }
        finally
        {
            root.Delete(true);
        }

        async Task OpenOrder(SessionRenderer target, bool configure)
        {
            target.LoadLayout(root.FullName);
            await SelectResumeDensity(target);
            await Press(target, ConsoleKey.UpArrow);
            await Press(target, ConsoleKey.UpArrow);
            await Press(target, ConsoleKey.Enter);
            if (configure)
            {
                await Press(target, ConsoleKey.RightArrow);
            }
            for (var i = 0; i < 4; i++)
            {
                await Press(target, ConsoleKey.DownArrow);
            }
            await Press(target, ConsoleKey.Enter);
        }
    }

    [Fact]
    public async Task SessionSidebarMenu_EditsFieldsAndRestoresPreferences()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            await SelectResumeDensity(renderer);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.Enter);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.LeftArrow);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.Enter);
            await Press(renderer, ConsoleKey.DownArrow);
            await Press(renderer, ConsoleKey.Spacebar);
            await Press(renderer, ConsoleKey.Escape);
            await Press(renderer, ConsoleKey.Escape);
            await Press(renderer, ConsoleKey.Escape);

            using var restored = new SessionRenderer();
            restored.LoadLayout(root.FullName);
            await Press(restored, ConsoleKey.F10);
            using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            var options = saved.RootElement.GetProperty("sessionSidebar");
            Assert.True(options.GetProperty("compact").GetBoolean());
            Assert.False(options.GetProperty("folding").GetBoolean());
            Assert.Equal(0, options.GetProperty("spacing").GetInt32());
            Assert.Equal("Custom", options.GetProperty("preset").GetString());
            var fields = options.GetProperty("customFields").EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Contains("Current session.Topic", fields);
            Assert.DoesNotContain("Current session.Provider", fields);
            Assert.Contains("Session cache.Read", fields);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task StatusLineMenu_ChoosesOrdersAndResetsFields()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var line = new StatusLineSettings(false, ["model"], [new("model", true)]);
        renderer.SetStatusLine(line.Enabled, line.Fields, line.Rules, line.DropOrder, line.TitleCase);
        renderer.SaveStatusLine = saved =>
        {
            line = saved;
            renderer.SetStatusLine(saved.Enabled, saved.Fields, saved.Rules, saved.DropOrder, saved.TitleCase);
        };
        renderer.SeedComposer("draft");
        await SelectResumeDensity(renderer);
        await Press(renderer, ConsoleKey.UpArrow);
        await Press(renderer, ConsoleKey.Enter);
        var menu = renderer.PaintStatusLineMenu(80, 24);
        Assert.Contains("Reset", menu[18].Plain);
        Assert.Contains("Back", menu[19].Plain);
        await Press(renderer, ConsoleKey.DownArrow);
        await Press(renderer, ConsoleKey.Spacebar);
        Assert.False(line.TitleCase);
        Assert.False(line.Enabled);
        await Press(renderer, ConsoleKey.DownArrow);
        await Press(renderer, ConsoleKey.Enter);
        await Press(renderer, ConsoleKey.Spacebar);
        Assert.True(line.Enabled);
        Assert.Equal(["model", "mode"], line.Fields);
        Assert.Single(line.Rules);
        await Press(renderer, ConsoleKey.UpArrow);
        await Press(renderer, ConsoleKey.UpArrow);
        var fields = renderer.PaintStatusLineMenu(80, 24);
        Assert.Contains("Status line fields: Performance", fields[0].Plain);
        Assert.Contains("request-output-rate", fields[18].Plain);
        Assert.Contains("Back", fields[19].Plain);
        await Press(renderer, ConsoleKey.Escape);
        await Press(renderer, ConsoleKey.DownArrow);
        await Press(renderer, ConsoleKey.Enter);
        await Press(renderer, ConsoleKey.RightArrow);
        Assert.Equal(["mode", "model"], line.Fields);
        Assert.Contains("(1) mode", renderer.PaintStatusLineMenu(80, 24)[1].Plain);
        await Press(renderer, ConsoleKey.Escape);
        await Press(renderer, ConsoleKey.DownArrow);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Equal(StatusLineSettings.DefaultFields, line.Fields);
        Assert.Empty(line.Rules);
        Assert.False(line.TitleCase);
        Assert.True(line.Enabled);
        await Press(renderer, ConsoleKey.Escape);
        await Press(renderer, ConsoleKey.Escape);
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Visibility_MapsAllRowsAndPreservesDraft()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.SeedComposer("draft");
        var changes = new List<VerboseTarget>();
        renderer.SetVisibility = (target, _) => changes.Add(target);
        await Press(renderer, ConsoleKey.F3);
        var menu = renderer.PaintVisibility(80, 24);
        Assert.Equal(24, menu.Count);
        Assert.Contains("Content visibility", menu[0].Plain);
        Assert.Contains("Esc", menu[^2].Plain);
        for (var i = 0; i < 7; i++)
        {
            await Press(renderer, ConsoleKey.Spacebar);
            await Press(renderer, ConsoleKey.DownArrow);
        }
        Assert.Equal([VerboseTarget.Calls, VerboseTarget.Results, VerboseTarget.Tools, VerboseTarget.Commands,
            VerboseTarget.Thinking, VerboseTarget.Approvals, VerboseTarget.Review], changes);
        await Press(renderer, ConsoleKey.F3);
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public async Task Visibility_ClickAndArrowsUseSharedResultsPreference()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.VerboseResults = true;
        renderer.SetVisibility = (target, value) =>
        {
            Assert.Equal(VerboseTarget.Results, target);
            renderer.VerboseResults = value;
        };
        await Press(renderer, ConsoleKey.F3);
        var click = "\u001b[<0;5;5M";
        Assert.Null(await renderer.DispatchBurstAsync(click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
        Assert.False(renderer.VerboseResults);
        Assert.Contains(renderer.PaintVisibility(120, 40), line => line.Plain.Contains("Enable successful results"));
        await Press(renderer, ConsoleKey.RightArrow);
        Assert.True(renderer.VerboseResults);
        await Press(renderer, ConsoleKey.Escape);
    }

    [Fact]
    public async Task Sidebar_CyclesRecordedChildrenAndPursuitAndSkipsRemovedTabs()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            renderer.SetChildSessions([new() { Agent = "explore", Status = "completed" }], null, repaint: false);
            renderer.SetPursue(new("Check build", PursueStatus.Active));
            await Press(renderer, ConsoleKey.F12);
            await Press(renderer, ConsoleKey.F12);
            Assert.Equal("Agents", Detail());
            await Press(renderer, ConsoleKey.F12);
            Assert.Equal("Pursue", Detail());
            renderer.SetPursue(null);
            await Press(renderer, ConsoleKey.F12);
            Assert.Equal("Agents", Detail());
            renderer.SetChildSessions([], null, repaint: false);
            await Press(renderer, ConsoleKey.F12);
            Assert.Null(Detail());
        }
        finally
        {
            root.Delete(true);
        }

        string? Detail()
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            return json.RootElement.GetProperty("sidebarDetail").GetString();
        }
    }

    [Fact]
    public async Task Dispatch_SidebarRestoresLastTabAfterClosing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            await Press(renderer, ConsoleKey.F10);
            await Press(renderer, ConsoleKey.F12);
            await Press(renderer, ConsoleKey.F10);
            var path = Path.Combine(root.FullName, "transcript.json");
            using var closed = JsonDocument.Parse(File.ReadAllText(path));
            Assert.False(closed.RootElement.GetProperty("todoSidebar").GetBoolean());
            using var restored = new SessionRenderer();
            restored.LoadLayout(root.FullName);
            await Press(restored, ConsoleKey.F10);
            using var open = JsonDocument.Parse(File.ReadAllText(path));
            Assert.True(open.RootElement.GetProperty("todoSidebar").GetBoolean());
            Assert.True(open.RootElement.GetProperty("sidebarSession").GetBoolean());

            using var resumed = new SessionRenderer();
            resumed.LoadLayout(root.FullName);
            resumed.SetTodos([new(" ", "restored task")]);
            Assert.Empty(resumed.TodoLines(120));
            await Press(resumed, ConsoleKey.F12);
            Assert.Empty(resumed.TodoLines(120));
            await Press(resumed, ConsoleKey.F10);
            Assert.Contains(resumed.TodoLines(120), line => line.Plain.Contains("restored task"));
            resumed.SetTodoBar(false, 4);
            Assert.Empty(resumed.TodoLines(120));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Dispatch_KeyboardAndClick_ToggleSameCardWithoutSubmittingDraft()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.SeedComposer("draft");
        renderer.WriteHistory([new ChatReasoningItem(new ReasoningContent(
            [new ReasoningText("sample", ReasoningTextKind.Summary)]))]);
        string Frame() => string.Join("\n", renderer.TranscriptRows(80, 16).Select(line => line.Plain));
        Assert.DoesNotContain("sample", Frame());
        await Press(renderer, ConsoleKey.F5);
        var selected = Assert.Single(renderer.TranscriptRows(80, 16), line => line.Plain.StartsWith("› "));
        Assert.DoesNotContain("reverse", selected.Markup);
        await Press(renderer, ConsoleKey.Enter);
        Assert.Contains("sample", Frame());
        await Press(renderer, ConsoleKey.Escape);
        var header = Array.FindIndex(Frame().Split('\n'), line => line.Contains("▾"));
        Assert.True(header >= 0);
        var click = $"\u001b[<0;5;{header + 1}M";
        Assert.Null(await renderer.DispatchBurstAsync(click.Select(c => new ConsoleKeyInfo(c, default, false, false, false)).ToArray(),
            _ => false, default, checkSize: false));
        Assert.DoesNotContain("sample", Frame());
        Assert.Contains("draft", renderer.ProjectComposer(80, 8).Lines[0].Plain);
    }

    [Fact]
    public void LoadLayout_OldWidthSetting_KeepsWideComposerAndUserCardLeftAligned()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "transcript.json"), """{"fullWidth":false}""");
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            renderer.SeedComposer("draft");
            Assert.StartsWith("Work", renderer.ProjectComposer(180, 8).Lines[0].Plain);
            renderer.WriteHistory([new ChatMessage(ChatRole.User, string.Join("\n", Enumerable.Repeat("preview", 57)))]);
            var rows = renderer.TranscriptRows(178, 20);
            Assert.Single(rows, row => row.Plain.Contains("You · 16 of 57 lines"));
            Assert.Single(rows, row => row.Plain.Contains('╭'));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Dispatch_LayoutMenu_SavesWebDefaultsAndCyclesGrouping()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var renderer = new SessionRenderer();
            renderer.LoadLayout(root.FullName);
            await Press(renderer, ConsoleKey.F4);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.Escape);
            using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            var values = file.RootElement;
            Assert.Equal("each", values.GetProperty("toolGrouping").GetString());
            Assert.Equal("done", values.GetProperty("process").GetString());
            Assert.Equal("done", values.GetProperty("thinking").GetString());
            Assert.Equal("done", values.GetProperty("tools").GetString());
            Assert.False(values.GetProperty("reopenPrevious").GetBoolean());
            Assert.False(values.GetProperty("reportFolding").GetBoolean());
            Assert.False(values.GetProperty("collapseReports").GetBoolean());
            Assert.Equal("collapsed", values.GetProperty("childNotes").GetString());
            Assert.Equal(16, values.GetProperty("preview").GetInt32());
            Assert.True(values.GetProperty("fadeIn").GetBoolean());
            Assert.False(values.TryGetProperty("fullWidth", out _));
            Assert.Equal(0, values.GetProperty("messageSpacing").GetInt32());
            Assert.Equal(1, values.GetProperty("todoSpacing").GetInt32());
            Assert.Equal("comfortable", values.GetProperty("resumeDensity").GetString());
            await SelectResumeDensity(renderer);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.LeftArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.UpArrow);
            await Press(renderer, ConsoleKey.RightArrow);
            await Press(renderer, ConsoleKey.Escape);
            using var updated = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "transcript.json")));
            Assert.Equal("expanded", updated.RootElement.GetProperty("childNotes").GetString());
            Assert.True(updated.RootElement.GetProperty("reportFolding").GetBoolean());
            Assert.True(updated.RootElement.GetProperty("collapseReports").GetBoolean());
            Assert.Equal("spacious", updated.RootElement.GetProperty("resumeDensity").GetString());
            Assert.Equal(0, updated.RootElement.GetProperty("todoSpacing").GetInt32());
            Assert.True(updated.RootElement.GetProperty("todoSidebar").GetBoolean());
            Assert.Equal(1, updated.RootElement.GetProperty("messageSpacing").GetInt32());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Dispatch_LastCallNearBottom_RevealsOutputAndPreservesBorderColors()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.WriteHistory([
            new ChatMessage(ChatRole.User, "find releases"),
            JsonToolCall("1", "bash", "{}"),
            new ToolResult("1", "first", ToolResultStatus.Success),
            JsonToolCall("2", "bash", "{}"),
            new ToolResult("2", "second", ToolResultStatus.Success),
            JsonToolCall("3", "bash", "{}"),
            new ToolResult("3", "third", ToolResultStatus.Success),
            JsonToolCall("4", "websearch", """{"query":"releases"}"""),
            new ToolResult("4", "last search result", ToolResultStatus.Success),
            new ChatMessage(ChatRole.Assistant, "finished")
        ]);
        IReadOnlyList<PaintLine> Frame() => renderer.TranscriptRows(80, 12);
        Frame();
        await Press(renderer, ConsoleKey.F5);
        await Press(renderer, ConsoleKey.Enter);
        await Press(renderer, ConsoleKey.End);
        var collapsed = Assert.Single(Frame(), line => line.Plain.Contains("› ╭─▸ Tool"));
        Assert.Contains($"[{Theme.Accent}]", collapsed.Markup);
        await Press(renderer, ConsoleKey.Enter);
        var opened = Frame();
        Assert.Contains(opened, line => line.Plain.Contains("last search result"));
        var top = Array.FindIndex(opened.ToArray(), line => line.Plain.Contains("› ╭─▾ Tool"));
        Assert.True(top >= 0);
        Assert.All(opened.Skip(top).Take(3), line => Assert.Contains($"[{Theme.Accent}]", line.Markup));
        await Press(renderer, ConsoleKey.Enter);
        Assert.DoesNotContain(Frame(), line => line.Plain.Contains("last search result"));
    }

    [Fact]
    public async Task Dispatch_FailedGroup_FocusLeavesFailureColorIntact()
    {
        using var renderer = new SessionRenderer();
        renderer.LoadLayout(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        renderer.WriteHistory([
            JsonToolCall("1", "webfetch", "{}"),
            new ToolResult("1", "unavailable", new ToolResultStatus("error"))
        ]);
        renderer.TranscriptRows(80, 12);
        await Press(renderer, ConsoleKey.F5);
        var focused = Assert.Single(renderer.TranscriptRows(80, 12), line => line.Plain.StartsWith("› "));
        Assert.Contains($"[{Theme.Fail}]", focused.Markup);
        Assert.Contains($"[{Theme.Selected}]›[/]", focused.Markup);
    }

    private static async Task Press(SessionRenderer renderer, ConsoleKey key) =>
        Assert.Null(await renderer.DispatchBurstAsync([new ConsoleKeyInfo('\0', key, false, false, false)],
            _ => false, default, checkSize: false));
}
