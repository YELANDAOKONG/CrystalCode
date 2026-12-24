using CrystalCode.Display.Cards;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;
using Xunit;

namespace CrystalCode.Display.Tests.Cards;

[Collection("Theme")]
public sealed class SessionSidebarTests
{
    [Theory]
    [InlineData(28, true)]
    [InlineData(44, false)]
    public void ContextDiagnostics_AreOptionalAndDistinguishEstimateZeroAndMissing(int width, bool compact)
    {
        var chrome = new ShellChrome
        {
            EstimatorName = "classic", EstimatorFallback = true,
            CompactionLimit = 150_000, CompactionHeadroom = 12_000, CompactionHeadroomEstimated = true
        };
        var transcript = Enumerable.Repeat(PaintLine.Blank, 120).ToArray();
        string Render(SessionSidebarOptions options)
        {
            var rows = SessionSidebar.Attach(transcript, [], width, chrome, true, true, options: options);
            Assert.All(rows, row => Assert.True(TextWidth.Measure(row.Plain) <= width));
            return string.Join("\n", rows.Select(row => row.Plain));
        }

        var full = new SessionSidebarOptions(Compact: compact, Preset: "Full");
        var text = Render(full);
        var estimator = Assert.Single(text.Split('\n'), line => line.Contains("Estimator:", StringComparison.Ordinal));
        Assert.EndsWith("Estimator: classic", estimator.TrimEnd());
        Assert.DoesNotContain("Fallback from:", text);
        Assert.DoesNotContain("Next launch:", text);
        Assert.Contains("Compact at: 150K", text);
        Assert.Contains("Headroom: ~12K", text);
        foreach (var preset in new[] { "Default", "Standard", "Minimal" })
        {
            var rendered = Render(full with { Preset = preset });
            Assert.DoesNotContain("Estimator:", rendered);
            Assert.DoesNotContain("Compact at:", rendered);
        }

        var context = SessionSidebarOptions.Groups.Single(group => group.Title == "Context");
        Assert.DoesNotContain(context.Fields, field => field.Label is "Fallback from" or "Next launch");
        var custom = SessionSidebarOptions.Default.ToggleFields(context, "Headroom").ToggleFields(context, "Estimator");
        Assert.Contains("Estimator: classic", Render(custom));
        Assert.Contains("Headroom: ~12K", Render(custom));
        Assert.DoesNotContain("Compact at:", Render(custom));
        chrome.EstimatorName = "";
        chrome.CompactionHeadroom = 0;
        chrome.CompactionHeadroomEstimated = false;
        var reported = Render(full);
        Assert.Contains("Headroom: 0", reported);
        Assert.DoesNotContain("Estimator:", reported);
        chrome.CompactionHeadroom = null;
        Assert.DoesNotContain("Headroom:", Render(full));
        Assert.Contains("Compact at: 150K", Render(full));
    }

    [Fact]
    public void ContextDiagnostics_UseTheSameThemeRulesAsStatusLine()
    {
        try
        {
            Assert.True(Theme.TryApply(new Dictionary<string, string> { ["status.token-estimator"] = "teal" },
                new Dictionary<string, IReadOnlyList<GaugeRule>>
                {
                    ["token-estimator"] = [new(null, null, ["adaptive"], null, "yellow")],
                    ["context-compaction-headroom"] = [new(0, 15_000, [], null, "red")]
                }, out var error), error);
            var chrome = new ShellChrome
            {
                EstimatorName = "adaptive", CompactionLimit = 150_000, CompactionHeadroom = 12_000,
                CompactionHeadroomEstimated = true, CustomStatusLine = true,
                StatusLineFields = ["token-estimator", "context-compaction-headroom"]
            };
            string Sidebar() => string.Join("\n", SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 60).ToArray(),
                [], 28, chrome, true, true, options: new(Preset: "Full")).Select(row => row.Markup));

            Assert.Contains("[yellow]adaptive[/]", Sidebar());
            Assert.Contains("[yellow]Est adaptive[/]", chrome.StatusLine(100).Markup);
            Assert.Contains("[red]~12K[/]", Sidebar());
            Assert.Contains("[red]Compact in ~12K[/]", chrome.StatusLine(100).Markup);
            chrome.EstimatorName = "classic";
            Assert.Contains("[teal]classic[/]", Sidebar());
        }
        finally
        {
            Theme.Reset();
        }
    }

    [Fact]
    public void PerformanceAndToolOutcomes_RespectPresetsAndFieldSelection()
    {
        var chrome = new ShellChrome
        {
            Details = new()
            {
                FirstToken = TimeSpan.FromMilliseconds(123), RequestDuration = TimeSpan.FromSeconds(2),
                OutputRate = 25, AverageRate = 12.5, Retries = 3, Succeeded = 8, Failed = 1, Rejected = 1,
                SuccessRate = 80, Compactions = 2, LastCompaction = DateTimeOffset.Now, CompactionDuration = TimeSpan.FromSeconds(4)
            }
        };
        string Render(SessionSidebarOptions options) => string.Join("\n", SessionSidebar.Attach(
            Enumerable.Repeat(PaintLine.Blank, 120).ToArray(), [], 44, chrome, true, true, options: options)
            .Select(row => row.Plain));
        var full = Render(new(Preset: "Full"));
        foreach (var value in new[] { "First token: 123 ms", "Duration: 2 s", "Output speed: 25 t/s", "12.5 t/s",
            "Success rate: 80%", "Compactions: 2", "Last compact:", "Compact time: 4 s" })
        {
            Assert.Contains(value, full);
            Assert.DoesNotContain(value, Render(new()));
        }
        var custom = SessionSidebarOptions.Default.ToggleFields(
            SessionSidebarOptions.Groups.Single(group => group.Title == "Performance"), "First token");
        Assert.Contains("First token: 123 ms", Render(custom));
        Assert.DoesNotContain("Output speed:", Render(custom));
    }

    [Fact]
    public void Full_AddsSessionDetailsWithoutChangingEarlierPresets()
    {
        var now = DateTimeOffset.UtcNow;
        var chrome = new ShellChrome
        {
            ReplayTime = now, ContextFraction = 0.75, ContextLeft = "CTX 25.0% Left",
            RemainingTokens = "250", RequestReasoning = "12 Reasoning",
            TotalCache = new("100 Input", 25m, "0 Write", Requests: "8", Coverage: "6/8"),
            Details = new() { Started = now.AddMinutes(-2), Turns = 3, Image = "vision", McpServers = 2 },
            RequestStarted = now.AddSeconds(-5), ActiveTools = "read", AgentsCompleted = 2
        };
        string Render(string preset) => string.Join("\n", SessionSidebar.Attach(
            Enumerable.Repeat(PaintLine.Blank, 120).ToArray(), [new("x", "done"), new(" ", "pending")],
            44, chrome, true, true, options: new(Preset: preset)).Select(row => row.Plain));
        var full = Render("Full");
        foreach (var text in new[] { "Left:     25.0%", "Remaining: 250", "Reasoning: 12", "Reported: 6/8",
            "Write 5m: 0", "Miss rate: 25%", "Tool:     read", "Request:  5s", "Todos:    1/2",
            "Duration: 2m0s", "Image:    vision", "MCP servers: 2" })
        {
            Assert.Contains(text, full);
            Assert.DoesNotContain(text, Render("Default"));
            Assert.DoesNotContain(text, Render("Standard"));
            Assert.DoesNotContain(text, Render("Minimal"));
        }
        Assert.DoesNotContain("Write 1h:", full);
        Assert.DoesNotContain("Video:", full);
    }

    [Fact]
    public void CompactFull_PreservesReasoningAndCacheCoverageInNarrowColumns()
    {
        var chrome = new ShellChrome
        {
            RequestReasoning = "12 Reasoning", SessionReasoning = "34 Reasoning",
            LastCache = new("10 Input", 0m), TotalCache = new("100 Input", 25m, Coverage: "6/8")
        };
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 100).ToArray(), [], 28,
            chrome, true, true, options: new(Compact: true, Preset: "Full"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Reason       12      34"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Miss %       0%     25%"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Reported            6/8"));
        Assert.All(rows, row => Assert.True(TextWidth.Measure(row.Plain) <= 28));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GroupOrder_CompactPairsUseTheFirstPositionAndSingleGroupsKeepTheirOwn(bool both)
    {
        var chrome = new ShellChrome { Model = "main", RequestInput = both ? "10 Request In" : "", SessionInput = "20 Session In" };
        var options = new SessionSidebarOptions(Compact: true, GroupOrder: ["Last request tokens", "Current session", "Session tokens"]);
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 40).ToArray(), [], 28, chrome, true, true, options: options);
        Assert.Contains(both ? "Tokens" : "Current session", rows[2].Plain);
        Assert.Single(rows, row => row.Plain.Contains("Input"));
        Assert.Contains(rows, row => row.Plain.Contains(both ? "Last Session" : "Session tokens"));
    }

    [Fact]
    public void GroupOrder_ClassicPaginatesInTheSelectedOrder()
    {
        var options = new SessionSidebarOptions(GroupOrder: ["Session cache", "Activity"]);
        var chrome = new ShellChrome { SessionCacheHitRate = 80m };
        var left = Enumerable.Repeat(PaintLine.Blank, 6).ToArray();
        var first = SessionSidebar.Attach(left, [], 28, chrome, true, true, options: options);
        var second = SessionSidebar.Attach(left, [], 28, chrome, true, true, page: 1, options: options);
        Assert.Contains("Session cache", first[2].Plain);
        Assert.Contains("Activity", second[2].Plain);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 12)]
    [InlineData(1, 23)]
    public void ContextBar_UsesAvailableWidthAndIsOptional(double fraction, int filled)
    {
        var chrome = new ShellChrome { ContextFraction = fraction };
        var group = SessionSidebarOptions.Groups.Single(section => section.Title == "Context");
        var custom = new SessionSidebarOptions().ToggleFields(group, "Progress bar");
        string Render(SessionSidebarOptions settings) => string.Join("\n", SessionSidebar.Attach(
            Enumerable.Repeat(PaintLine.Blank, 40).ToArray(), [], 28, chrome, true, true, options: settings)
            .Select(row => row.Plain));
        var bar = new string('━', filled) + new string('─', 23 - filled);
        Assert.Equal("Custom", custom.Preset);
        Assert.False(SessionSidebarOptions.Default.Visible("Context", "Progress bar"));
        var rows = Render(custom).Split('\n');
        var context = Array.FindIndex(rows, row => row.Contains("Context"));
        Assert.EndsWith(bar, rows[context + 1].TrimEnd());
        Assert.Contains("Used:", Render(new()).Split('\n')[context + 1]);
        chrome.ContextFraction = null;
        Assert.Equal(Render(new()), Render(custom));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SessionPaging_PreservesSectionsWithDifferentSpacing(int spacing)
    {
        var left = Enumerable.Repeat(PaintLine.Blank, 6).ToArray();
        var chrome = new ShellChrome { Model = "small", ContextUsed = "CTX 20%", RequestInput = "123 Request In" };
        var tabs = new SidebarTabs(false, false);
        var pages = Enumerable.Range(0, 3).Select(page => SessionSidebar.Attach(left, [], 28, chrome, true, true,
            page, available: tabs, options: new(Preset: "Minimal", Spacing: spacing, Folding: true))).ToArray();
        Assert.Contains("1/3", pages[0][0].Plain);
        Assert.Contains("Current session", pages[0][2].Plain);
        Assert.Contains("Context", pages[1][2].Plain);
        Assert.Contains("Last request tokens", pages[2][2].Plain);
        Assert.Equal("Last request tokens", tabs.SectionRows[2]);
        Assert.Contains("123", pages[2][3].Plain);
    }

    [Fact]
    public void Compact_AlignsBothScopesAndPreservesMissingValuesAtMinimumWidth()
    {
        var chrome = new ShellChrome
        {
            RequestInput = "123 Request In", SessionInput = "1.2M Session In",
            SessionOutput = "93k Session Out", RequestCacheHitRate = 0m, SessionCacheHitRate = 87.65m
        };
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 30).ToArray(), [], 28,
            chrome, true, true, options: new(Compact: true, Spacing: 0));
        Assert.Contains(rows, row => row.Plain.EndsWith("Last Session"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Input       123    1.2M"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Output              93k"));
        Assert.Contains(rows, row => row.Plain.EndsWith("Hit rate     0%  87.65%"));
        Assert.All(rows, row => Assert.True(TextWidth.Measure(row.Plain) <= 28));
    }

    [Fact]
    public void PresetsAndCustomFields_KeepSelectedValuesAndHideEmptyGroups()
    {
        var chrome = new ShellChrome
        {
            Model = "model", Provider = "provider", SessionId = "saved", Approval = "Full",
            RequestCacheHitRate = 70m, RequestCacheRead = "700 Cache Read"
        };
        string Render(SessionSidebarOptions options) => string.Join("\n", SessionSidebar.Attach(
            Enumerable.Repeat(PaintLine.Blank, 40).ToArray(), [], 44, chrome, true, true, options: options)
            .Select(row => row.Plain));
        var minimal = new SessionSidebarOptions(Preset: "Minimal");
        Assert.Contains("Provider:", Render(new()));
        Assert.Contains("Approval:", Render(new(Preset: "Standard")));
        Assert.DoesNotContain("Approval:", Render(minimal));
        Assert.DoesNotContain("Read:", Render(minimal));
        Assert.Contains("70%", Render(minimal));
        var custom = minimal.ToggleFields(SessionSidebarOptions.Groups[0], "Provider");
        Assert.Equal("Custom", custom.Preset);
        Assert.Contains("Provider:", Render(custom));
        Assert.DoesNotContain("Activity", Render(custom));
        var all = custom.ToggleFields(SessionSidebarOptions.Groups[0]);
        Assert.Contains("Approval:", Render(all));
        Assert.DoesNotContain("Current session", Render(all.ToggleFields(SessionSidebarOptions.Groups[0])));
    }

    [Fact]
    public void Folding_OnlyRegistersVisibleHeadingsWhenEnabled()
    {
        var tabs = new SidebarTabs(false, false);
        var options = new SessionSidebarOptions().ToggleFold("Current session");
        string Render(SessionSidebarOptions settings) => string.Join("\n", SessionSidebar.Attach(
            Enumerable.Repeat(PaintLine.Blank, 24).ToArray(), [], 28, new() { Model = "test" },
            true, true, available: tabs, options: settings).Select(row => row.Plain));
        Assert.Contains("Model:", Render(options));
        Assert.Empty(tabs.SectionRows);
        Assert.DoesNotContain("Model:", Render(options with { Folding = true }));
        Assert.Equal("Current session", tabs.SectionRows[2]);
        Assert.Contains("Model:", Render(options with { Folding = false }));
        Assert.Empty(tabs.SectionRows);
    }

    [Fact]
    public void NarrowSidebar_AllTabsAreClickableAndPagesFitOnRule()
    {
        var tabs = new SidebarTabs(true, true);
        var left = Enumerable.Repeat(PaintLine.Blank, 4).ToArray();
        var rows = SessionSidebar.Attach(left, [], 28, new(), true, true, available: tabs, detail: "Pursue",
            sections: [new("Pursue", ("Status", "active"), ("Checks", "2"))]);

        Assert.EndsWith("Todo Info Agents Pursue", rows[0].Plain);
        Assert.EndsWith("1/2", rows[1].Plain);
        Assert.Contains("active", rows[3].Plain);
        Assert.True(tabs.HitPage(1, 24));
        Assert.True(tabs.HitPage(1, 26));
        Assert.False(tabs.HitPage(0, 24));
        Assert.False(tabs.HitPage(1, 23));
        foreach (var name in new[] { "Agents", "Pursue" })
        {
            var start = rows[0].Plain.IndexOf(name, StringComparison.Ordinal);
            Assert.Equal(name, tabs.Hit(28, start));
            Assert.Equal(name, tabs.Hit(28, start + name.Length - 1));
        }
    }

    [Fact]
    public void PageCounter_TracksVisibleHeaderAndClearsWhenContentFits()
    {
        var tabs = new SidebarTabs(false, false);
        var left = Enumerable.Repeat(PaintLine.Blank, 4).ToArray();
        var rows = SessionSidebar.Attach(left, [], 28, new(), true, true, available: tabs);
        var slash = rows[0].Plain.IndexOf('/');
        Assert.True(slash > 0);
        Assert.True(tabs.HitPage(0, slash));
        Assert.False(tabs.HitPage(1, slash));
        Assert.False(tabs.HitPage(0, 27));

        SessionSidebar.Attach(left, [], 28, new(), false, true, available: tabs);
        Assert.False(tabs.HitPage(0, slash));
    }

    [Theory]
    [InlineData(false, false, "Todos Session")]
    [InlineData(true, false, "Todos Session Agents")]
    [InlineData(false, true, "Todos Session Pursue")]
    [InlineData(true, true, "Todos Session Agents Pursue")]
    public void Tabs_FollowRecordedState(bool children, bool pursuit, string expected)
    {
        var tabs = new SidebarTabs(children, pursuit);
        Assert.Equal(expected, string.Join(" ", tabs.Names));
        Assert.Equal(children ? "Agents" : "Session", tabs.Active(true, "Agents"));
        Assert.Equal(pursuit ? "Pursue" : "Session", tabs.Active(true, "Pursue"));
    }

    [Theory]
    [InlineData(80, 28)]
    [InlineData(96, 32)]
    [InlineData(120, 40)]
    [InlineData(240, 44)]
    public void Width_ReservesRoomForTranscript(int columns, int expected)
    {
        Assert.Equal(expected, SessionSidebar.Width(columns));
    }

    [Fact]
    public void Session_NarrowPagesExposeUsageAndFullIdentity()
    {
        var chrome = new ShellChrome
        {
            SessionId = "0123456789abcdef0123456789abcdef", ServiceTier = "Tier Priority",
            SessionInput = "47.8k Session In", RequestOutput = "711 Request Out",
            RequestCacheHitRate = 60m, RequestCacheRead = "60 Cache Read",
            RequestCacheWrite = "0 Cache Write", RequestCacheMiss = "40 Cache Miss Tokens",
            SessionCacheHitRate = 72.5m, SessionCacheRead = "10k Cache Read"
        };
        var left = Enumerable.Repeat(PaintLine.Blank, 16).ToArray();
        var pages = Enumerable.Range(0, 4).SelectMany(page =>
            SessionSidebar.Attach(left, [], 28, chrome, true, true, page)).ToArray();
        var text = string.Join("\n", pages.Select(row => row.Plain));
        Assert.Matches(@"Todos   Session +1/\d+$", pages[0].Plain);
        Assert.Matches(@"Todos   Session +2/\d+$", pages[16].Plain);
        Assert.DoesNotContain("Shift+F12", text);
        Assert.Contains("Tier:     Priority", text);
        Assert.Contains("Input:    47.8k", text);
        Assert.Contains("Output:   711", text);
        Assert.Contains("Last request cache", text);
        Assert.Contains("Hit rate: 60%", text);
        Assert.Contains("Read:     60", text);
        Assert.Contains("Write:    0", text);
        Assert.Contains("Miss:     40", text);
        Assert.Contains("Hit rate: 72.5%", text);
        Assert.Contains("Read:     10k", text);
        Assert.Contains("abcdef", text);
        Assert.All(pages, row => Assert.True(TextWidth.Measure(row.Plain) <= 28));
    }

    [Fact]
    public void Session_LabelsValuesAndShowsCapacityOnlyOnce()
    {
        var chrome = new ShellChrome
        {
            Model = "gpt-6-luna", Provider = "Local", Approval = "Full", Thinking = "Think High",
            ContextUsed = "CTX ~1.9%", ContextTokens = "~16.4k / 872k CTX", ContextWindow = "Context 872k",
            WorkspaceRoot = "/projects/CrystalCode"
        };
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 30).ToArray(), [], 44, chrome, true, true);
        var text = string.Join("\n", rows.Select(row => row.Plain));
        Assert.Contains("Model:    gpt-6-luna", text);
        Assert.Contains("Provider: Local", text);
        Assert.Contains("Mode:     Work", text);
        Assert.Contains("Approval: Full", text);
        Assert.Contains("Thinking: High", text);
        Assert.Contains("Used:     ~1.9%", text);
        Assert.Contains("Tokens:   ~16.4k / 872k", text);
        Assert.DoesNotContain("Context 872k", text);
        Assert.Contains("Root:     /projects/CrystalCode", text);
    }

    [Fact]
    public void Attach_WrapsWideTextAfterScrollbarAndKeepsStatus()
    {
        var left = TranscriptScrollbar.Apply(Enumerable.Repeat(PaintLine.Blank, 12).ToArray(), 80, 30, 0);
        var rows = SessionSidebar.Attach(left,
            [new("~", new string('界', 20)), new("x", "[test]"), new(" ", "later")], 32, new(), false, true);
        Assert.Contains("1/3", rows[2].Plain);
        Assert.Contains("[~]", rows[4].Plain);
        Assert.Contains("界", rows[5].Plain);
        Assert.Contains("[x] [test]", rows[7].Plain);
        Assert.Contains("[ ] later", rows[9].Plain);
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.StartsWith(left[i].Plain, rows[i].Plain);
            Assert.True(TextWidth.Measure(rows[i].Plain) <= 112);
        }
    }

    [Theory]
    [InlineData(true, "Current session")]
    [InlineData(false, "No tasks yet")]
    public void Attach_MinimumWidthOmitsFooterAndSinglePageCounter(bool session, string expected)
    {
        var left = TranscriptScrollbar.Apply(Enumerable.Repeat(PaintLine.Blank, 26).ToArray(), 52, 0, 0);
        var rows = SessionSidebar.Attach(left, [], 28, new() { Model = "[test]" }, session, true);
        Assert.Contains("Todos   Session", rows[0].Plain);
        Assert.DoesNotContain("×", rows[0].Plain);
        Assert.EndsWith("Session", rows[0].Plain);
        Assert.EndsWith("│", rows[^3].Plain.TrimEnd());
        Assert.EndsWith("│", rows[^2].Plain.TrimEnd());
        Assert.EndsWith("│", rows[^1].Plain.TrimEnd());
        Assert.Contains(expected, rows[2].Plain);
        Assert.All(rows, row =>
        {
            Assert.True(TextWidth.Measure(row.Plain) <= 80);
            _ = new Spectre.Console.Markup(row.Markup);
        });
    }

    [Theory]
    [InlineData(0, 14, 0)]
    [InlineData(1, 14, 1)]
    [InlineData(2, 14, 2)]
    [InlineData(2, 8, 1)]
    [InlineData(2, 6, 0)]
    public void Todos_RespectSpacingWithoutHidingItems(int spacing, int height, int expected)
    {
        var left = Enumerable.Repeat(PaintLine.Blank, height).ToArray();
        var rows = SessionSidebar.Attach(left, [new(" ", "first"), new(" ", "second"), new(" ", "third")],
            32, new(), false, true, todoSpacing: spacing);
        var indices = Enumerable.Range(0, height).Where(i => rows[i].Plain.Contains("[ ]")).ToArray();
        Assert.Equal(3, indices.Length);
        Assert.Equal(expected + 1, indices[1] - indices[0]);
        Assert.Equal(expected + 1, indices[2] - indices[1]);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(45)]
    public void Todos_ShowAllSixTasksWhenTheyFit(int height)
    {
        var items = Enumerable.Range(1, 6).Select(i => new TodoBarItem(" ", $"task {i}")).ToArray();
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, height).ToArray(), items, 32, new(), false, true);
        Assert.EndsWith("Session", rows[0].Plain);
        Assert.Equal(6, rows.Count(row => row.Plain.Contains("[ ] task ")));
        Assert.Contains(rows, row => row.Plain.Contains("task 6"));
    }

    [Fact]
    public void Todos_ShortViewportPagesWithoutLosingTasks()
    {
        var left = Enumerable.Repeat(PaintLine.Blank, 5).ToArray();
        TodoBarItem[] items = [new("~", new string('a', 100)), new(" ", "second"), new("x", "third")];
        var first = SessionSidebar.Attach(left, items, 32, new(), false, true);
        var last = SessionSidebar.Attach(left, items, 32, new(), false, true, 1);
        Assert.EndsWith("1/2", first[0].Plain);
        Assert.Contains("[~]", first[3].Plain);
        Assert.Contains("second", first[4].Plain);
        Assert.EndsWith("2/2", last[0].Plain);
        Assert.Contains("1/3", last[2].Plain);
        Assert.Contains("third", last[4].Plain);
    }
}
