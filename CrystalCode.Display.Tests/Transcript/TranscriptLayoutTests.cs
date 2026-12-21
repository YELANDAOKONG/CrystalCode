using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using Xunit;

namespace CrystalCode.Display.Tests.Transcript;

public sealed class TranscriptLayoutTests
{
    [Fact]
    public void Attachments_StayColoredBelowPreviewAndWrapOnExpansion()
    {
        var log = new TranscriptLog();
        log.Configure(new(Preview: 1, FadeIn: false));
        log.AddUser(new("first\nsecond", [new(0, "Image", 3), new(0, "Audio", 1),
            new(0, "Video", 2), new(0, "Document", 4)]));
        var closed = log.BuildLines(36).ToArray();
        Assert.Equal(5, closed.Length);
        Assert.Contains("1 of 2 lines", closed[0].Plain);
        Assert.Contains("[Image #3] [Audio #1] +2 more", closed[3].Plain);
        Assert.Contains($"[{Theme.Image}][[Image #3]]", closed[3].Markup);
        Assert.Contains($"[{Theme.Custom}][[Audio #1]]", closed[3].Markup);
        Assert.Contains($"[{Theme.Muted}]+2 more", closed[3].Markup);
        Assert.Equal("first\nsecond", Assert.Single(log.Messages(36)).Entry.Markdown);

        log.Toggle(Assert.Single(log.Targets));
        var open = log.BuildLines(36).ToArray();
        Assert.Equal(7, open.Length);
        Assert.Contains("[Video #2] [Document #4]", open[5].Plain);
        Assert.Contains($"[{Theme.Plan}][[Video #2]]", open[5].Markup);
        Assert.Contains($"[{Theme.Accent}][[Document #4]]", open[5].Markup);
        Assert.All(open, line => Assert.Equal(36, line.Plain.Length));
    }

    [Fact]
    public void Attachments_AloneHaveNoSpacerOrPreview()
    {
        var log = new TranscriptLog();
        log.Configure(new(Preview: 1, FadeIn: false));
        log.AddUser(new(" ", [new(0, "Image", 9), new(1, "Document", 2)]));
        var lines = log.BuildLines(26).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Contains("[Image #9]", lines[1].Plain);
        Assert.Contains("[Document #2]", lines[2].Plain);
        Assert.Empty(log.Targets);
    }

    [Theory]
    [InlineData("off", "Off")]
    [InlineData("compact", "Compact")]
    [InlineData("expanded", "Expanded")]
    public void LiveBash_FormatsModeAndPreservesUnits(string mode, string label)
    {
        var menu = LayoutMenu.Paint(new(BashPreview: mode), LayoutMenu.BashPreviewRow, 100, 36, null);
        Assert.Contains(menu, row => row.Plain.Contains("Preview Mode") && row.Plain.Contains(label));
        Assert.Contains(menu, row => row.Plain.Contains("Output Lines") && row.Plain.Contains("6"));
        Assert.DoesNotContain(menu, row => row.Plain.Contains("Refresh Interval"));
    }

    [Fact]
    public void GroupOrder_IgnoresMissingAndRepeatedNamesAndAppendsNewSections()
    {
        var options = new SessionSidebarOptions(GroupOrder: ["Context", "Removed", "Context"]);
        var groups = options.Ordered(SessionSidebarOptions.Groups).ToArray();
        Assert.Equal("Context", groups[0].Title);
        Assert.Equal("Current session", groups[1].Title);
        Assert.Equal(SessionSidebarOptions.Groups.Length, groups.Length);
        Assert.Null(options.MoveGroup(0, 1).GroupOrder);
        var changed = new SessionSidebarMenu().Change(options, SessionSidebarMenu.FirstGroup, 1);
        Assert.True(changed.Visible("Context", "Progress bar"));
        Assert.True(changed.Visible("Current session", "Model"));
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(120, 36)]
    public void LongFieldList_HitTestsPaintedRowsAndPinsBack(int width, int height)
    {
        var page = new SettingsPage("Fields", "Esc back", 51) { PinnedRows = 1 };
        var items = Enumerable.Range(0, 50).Select(i => ($"Field {i}", "On", "Toggle")).Append(("Back", "", "")).ToArray();
        var rows = page.Paint(items, 49, width, height, null);
        Assert.Contains("Field 49", rows[height - 6].Plain);
        Assert.Equal(49, page.HitTest(height - 6, height));
        Assert.Equal(50, page.HitTest(height - 5, height));
        Assert.Contains("Back", rows[height - 5].Plain);
        Assert.Equal(50 - (height - 6), page.HitTest(1, height));
        page.Paint(items, 0, width, height, null);
        Assert.Equal(0, page.HitTest(1, height));
    }

    [Fact]
    public void SessionSidebar_DefaultIsSeparateFromFull()
    {
        var menu = new SessionSidebarMenu();
        var options = SessionSidebarOptions.Default;
        Assert.Equal("Default", options.Preset);
        Assert.Contains(LayoutMenu.Paint(new(), LayoutMenu.SessionRow, 80, 24, null),
            row => row.Plain.Contains("Session sidebar") && row.Plain.Contains("Default"));
        foreach (var preset in new[] { "Standard", "Minimal", "Full", "Custom", "Default" })
        {
            options = menu.Change(options, 1, 1);
            Assert.Equal(preset, options.Preset);
        }
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(120, 28)]
    [InlineData(160, 48)]
    public void SessionSidebarMenus_KeepOptionsAndBackClickable(int width, int height)
    {
        foreach (var menu in SessionSidebarOptions.Groups.Select(group => new SessionSidebarMenu(group))
            .Prepend(new SessionSidebarMenu()).Append(new SessionSidebarMenu(ordering: true)))
        {
            var rows = menu.Paint(new(), 0, width, height, null);
            Assert.Equal(height, rows.Count);
            Assert.Contains("╯", rows[^1].Plain);
            Assert.Contains("Esc", rows[^2].Plain);
            var back = Enumerable.Range(0, height).Single(row => menu.Page.HitTest(row, height) == menu.Page.Count - 1);
            Assert.Equal(height - 5, back);
            Assert.Contains("Back", rows[back].Plain);
            if (menu.Ordering)
            {
                var first = rows.Single(row => row.Plain.Contains("(1) Current session")).Plain;
                var tenth = rows.Single(row => row.Plain.Contains("(10) Models")).Plain;
                Assert.Equal(first.IndexOf("Current session", StringComparison.Ordinal),
                    tenth.IndexOf("Models", StringComparison.Ordinal));
                Assert.Matches(@"\[[^\]]*bold[^\]]*\]\(10\)\[/\]", rows.Single(row => row.Plain == tenth).Markup);
                Assert.Contains("Reset", rows[back - 1].Plain);
                Assert.Equal(menu.Page.Count - 2, menu.Page.HitTest(back - 1, height));
            }
            Assert.Equal(menu.Page.Count, Enumerable.Range(0, height).Count(row => menu.Page.HitTest(row, height) >= 0));
        }
    }

    [Fact]
    public void ChildNotes_StartClosedAndToggleTogetherWithoutReportFolding()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.AddChildNotes(["Estimated context: ~420 tokens", "Retry 1", "Child execution failed."]);
        var closed = log.BuildLines(80).ToArray();
        Assert.Contains(closed, line => line.Plain.Contains("Notes  (3)"));
        Assert.DoesNotContain(closed, line => line.Plain.Contains("Estimated context"));
        log.Toggle(Assert.Single(log.Targets));
        var open = log.BuildLines(80);
        Assert.Contains(open, line => line.Plain.Contains("420 tokens"));
        Assert.Contains(open, line => line.Plain.Contains("Retry 1"));
        Assert.Contains(open, line => line.Plain.Contains("Child execution failed."));
        log.Toggle(Assert.Single(log.Targets));
        Assert.Equal(closed, log.BuildLines(80));
        log.Configure(new(ChildNotes: "expanded"));
        Assert.Contains(log.BuildLines(80), line => line.Plain.Contains("420 tokens"));
        log.Configure(new(ChildNotes: "hidden"));
        Assert.Empty(log.BuildLines(80));
        Assert.Empty(log.Targets);
    }

    [Fact]
    public void Reports_RequireOptInAndKeepIndividualOverridesAcrossResize()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.Add(TranscriptKind.Note, "catalog", reportTitle: "/model");
        log.Add(TranscriptKind.Note, "ordinary note");
        var original = log.BuildLines(80).ToArray();
        Assert.Empty(log.Targets);
        Assert.Contains(original, line => line.Plain.Contains("catalog"));
        log.Configure(new(CollapseReports: true));
        Assert.Equal(original, log.BuildLines(80));
        Assert.Empty(log.Targets);
        log.Configure(new(ReportFolding: true));
        log.BuildLines(80);
        var target = Assert.Single(log.Targets);
        Assert.True(target.Open);
        log.Toggle(target);
        var closed = log.BuildLines(40);
        Assert.Contains(closed, line => line.Plain.Contains("▸ Report  /model"));
        Assert.DoesNotContain(closed, line => line.Plain.Contains("catalog"));
        Assert.Contains(closed, line => line.Plain.Contains("ordinary note"));
        log.Toggle(Assert.Single(log.Targets));
        log.Configure(new(ReportFolding: true, CollapseReports: true));
        log.Add(TranscriptKind.Note, "directories", reportTitle: "/access");
        var lines = log.BuildLines(80);
        Assert.Contains(lines, line => line.Plain.Contains("catalog"));
        Assert.DoesNotContain(lines, line => line.Plain.Contains("directories"));
        Assert.Equal(2, log.Targets.Count);
        log.Configure(new(CollapseReports: true));
        Assert.Contains(log.BuildLines(80), line => line.Plain.Contains("directories"));
        Assert.Empty(log.Targets);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Layout_MessageSpacing_SeparatesLiveAndCommittedBlocks(int spacing)
    {
        var log = new TranscriptLog();
        log.Configure(new(MessageSpacing: spacing));
        log.Add(TranscriptKind.User, "question");
        var first = log.BuildLines(80).Count;
        log.AppendLive(TranscriptKind.Assistant, "answer");
        var live = log.BuildLines(80).Select(line => line.Plain).ToArray();
        Assert.Equal(first, Assert.Single(log.Messages(80)).Height);
        Assert.All(live.Skip(first).Take(spacing), line => Assert.Empty(line));
        log.CommitLive();
        Assert.Equal(live, log.BuildLines(80).Select(line => line.Plain));
        var last = log.Messages(80).Last();
        Assert.Equal(first + spacing, last.Row);
        Assert.Equal(live.Length, last.Row + last.Height);
    }

    [Fact]
    public void Layout_ParallelResults_FoldWithTheirCallsAndPreserveMessages()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.Add(TranscriptKind.User, "question");
        log.SetActive(true);
        log.Add(TranscriptKind.Thinking, "work");
        log.Add(TranscriptKind.Tool, "first", toolName: "read", callId: "a");
        log.Add(TranscriptKind.Tool, "second", toolName: "read", callId: "b");
        log.Add(TranscriptKind.Error, "bad", callId: "b");
        log.Add(TranscriptKind.Result, "good", callId: "a");
        log.Add(TranscriptKind.Assistant, "answer");
        Assert.DoesNotContain("good", Text(log));
        Assert.DoesNotContain("bad", Text(log));
        log.Toggle(log.Targets.Single(t => t.Role == "Tool" && t.Index == 3));
        log.Toggle(log.Targets.Single(t => t.Role == "Tool" && t.Index == 2));
        Assert.Contains("good", Text(log));
        log.Toggle(log.Targets.Single(t => t.Role == "Tool" && t.Index == 2));
        Assert.DoesNotContain("good", Text(log));
        Assert.Contains("bad", Text(log));
        log.SetActive(false);
        var folded = Text(log);
        Assert.Contains("question", folded);
        Assert.Contains("answer", folded);
        Assert.Contains("Failed", folded);
        Assert.DoesNotContain("bad", folded);
        log.Toggle(Assert.Single(log.Targets));
        Assert.Contains("Tools", Text(log));
        log.Toggle(log.Targets.Single(t => t.Role == "Tools"));
        Assert.Contains("bad", Text(log));
        Assert.DoesNotContain("good", Text(log));
    }

    [Fact]
    public void Layout_LiveThinking_ManualStateSurvivesCommitAndResize()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.SetActive(true);
        log.AppendLive(TranscriptKind.Thinking, "initial");
        Assert.Contains("initial", Text(log));
        log.Toggle(Assert.Single(log.Targets));
        log.AppendLive(TranscriptKind.Thinking, " delta");
        Assert.DoesNotContain("initial", Text(log));
        log.CommitLive();
        log.SetActive(false);
        Assert.DoesNotContain("initial", Text(log));
        log.Toggle(Assert.Single(log.Targets));
        Assert.Contains("initial delta", string.Join("", log.BuildLines(50).Select(line => line.Plain)));
        log.VerboseThinking = false;
        Assert.Empty(log.BuildLines(80));
    }

    [Fact]
    public void Layout_PreviewAndReopen_HonorPreferences()
    {
        var log = new TranscriptLog();
        log.Configure(new(Preview: 4, ReopenPrevious: true));
        log.Add(TranscriptKind.User, "one\ntwo\nthree\nfour\nfive");
        log.Add(TranscriptKind.Thinking, "previous reasoning body");
        Assert.DoesNotContain("five", Text(log));
        Assert.Contains("You · 4 of 5 lines", Text(log));
        Assert.DoesNotContain("Message", Text(log));
        Assert.DoesNotContain("previous reasoning body", Text(log));
        log.Toggle(log.Targets[0]);
        log.SetActive(true);
        Assert.Contains("five", Text(log));
        Assert.Contains("previous reasoning body", Text(log));
        log.Add(TranscriptKind.Thinking, "new");
        Assert.DoesNotContain("previous reasoning body", Text(log));
        Assert.Contains("new", Text(log));
    }

    [Fact]
    public void Layout_InterleavedReviewPasses_StayInsideTheirToolAcrossRounds()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.SetActive(true);
        foreach (var id in new[] { "first", "second" })
        {
            log.Add(TranscriptKind.Tool, id, toolName: "bash", callId: id);
            log.Add(TranscriptKind.Approval, "", new Spectre.Console.Text($"Allowed {id}"), review: true, callId: id);
            log.Add(TranscriptKind.Result, $"Output {id}", callId: id);
        }
        Assert.DoesNotContain("Allowed", Text(log));
        Assert.Single(log.Targets, t => t.Role == "Tools");
        log.Toggle(log.Targets.Last(t => t.Role == "Tool"));
        Assert.Contains("Allowed second", Text(log));
        Assert.Contains("Output second", Text(log));
        Assert.DoesNotContain("Allowed first", Text(log));
        log.VerboseReview = false;
        Assert.DoesNotContain("Allowed", Text(log));
        log.VerboseReview = true;
        log.SetActive(false);
        Assert.DoesNotContain("Allowed", Text(log));
        Assert.DoesNotContain("Output", Text(log));
        log.Toggle(Assert.Single(log.Targets));
        Assert.Contains("Allowed second", Text(log));
    }

    [Theory]
    [InlineData("each", 0, 2)]
    [InlineData("group", 1, 2)]
    [InlineData("single-group", 1, 2)]
    [InlineData("line", 1, 2)]
    public void Layout_ProcessOff_GroupingRemainsIndependent(string grouping, int groups, int calls)
    {
        var log = new TranscriptLog();
        log.Configure(new(ToolGrouping: grouping, Process: "off", Tools: "off"));
        log.Add(TranscriptKind.Tool, "first", toolName: "read", callId: "a");
        log.Add(TranscriptKind.Tool, "second", toolName: "read", callId: "b");
        var lines = log.BuildLines(78);
        Assert.Equal(groups, log.Targets.Count(t => t.Role == "Tools"));
        Assert.Equal(calls, log.Targets.Count(t => t.Role == "Tool"));
        Assert.DoesNotContain(log.Targets, t => t.Role == "Process");
        foreach (var target in log.Targets)
        {
            Assert.Contains(target.Role, lines[target.Row].Plain);
        }
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(180, 30)]
    [InlineData(80, 34)]
    [InlineData(185, 44)]
    [InlineData(185, 52)]
    public void LayoutMenu_FillsScreenAndOnlyOptionsRespondToClicks(int width, int height)
    {
        var menu = LayoutMenu.Paint(new(), 12, width, height, null);
        Assert.Equal(height, menu.Count);
        Assert.All(menu, line => Assert.Equal(width, TextWidth.Measure(line.Plain)));
        if (height >= 29)
        {
            Assert.Contains(menu, line => line.Plain.Contains("Tools and folding"));
            Assert.Contains(menu, line => line.Plain.Contains("Messages"));
            Assert.Contains(menu, line => line.Plain.Contains("Sidebar and status line  ─"));
            Assert.Contains(menu, line => line.Plain.Contains("Live Bash"));
        }
        Assert.Contains("Esc", menu[^2].Plain);
        Assert.Contains("╯", menu[^1].Plain);
        string[] labels = ["Tool display", "Thinking", "Tool calls", "Process", "Reopen previous",
            "User preview", "Fade in", "Report folding", "Report initial state", "Child notes", "Message spacing", "Sidebar · F10", "Todo spacing", "Session sidebar", "Status line", "Resume density", "Preview Mode", "Output Lines"];
        var count = 0;
        for (var row = 0; row < height; row++)
        {
            var index = LayoutMenu.Page.HitTest(row, height);
            if (index >= 0)
            {
                Assert.Equal(count++, index);
                Assert.Contains(labels[index], menu[row].Plain);
            }
        }
        Assert.Equal(labels.Length, count);
        Assert.Contains(menu, line => line.Plain.Contains("› Todo spacing") && line.Plain.Contains("1 blank line"));
    }

    [Theory]
    [InlineData(78)]
    [InlineData(124)]
    public void Layout_NestedCards_ReflowAtTheirOwnWidthAndUseOneHeading(int width)
    {
        var log = new TranscriptLog();
        log.Configure(new(Tools: "off"));
        log.SetActive(true);
        log.Add(TranscriptKind.Thinking, "reasoning");
        log.Add(TranscriptKind.Tool, new string('界', 100), toolName: "read", callId: "a");
        log.Add(TranscriptKind.Result, "found", toolName: "read", callId: "a");
        var lines = log.BuildLines(width);
        var process = log.Targets.Single(t => t.Role == "Process");
        var group = log.Targets.Single(t => t.Role == "Tools");
        var call = log.Targets.Single(t => t.Role == "Tool");
        Assert.StartsWith("  ▾ Process", lines[process.Row].Plain);
        Assert.StartsWith("    ▾ Tools", lines[group.Row].Plain);
        Assert.StartsWith("      ╭─▾ Tool", lines[call.Row].Plain);
        Assert.StartsWith("      │", lines[call.Row + 1].Plain);
        Assert.Single(lines, line => line.Plain.StartsWith("        ╭─Result"));
        Assert.False(call.Contains(call.Row, 5));
        Assert.True(call.Contains(call.Row, 6));
        Assert.Equal(100, lines.Sum(line => line.Plain.Count(c => c == '界')));
        Assert.All(lines, line => Assert.True(TextWidth.Measure(line.Plain) <= width, line.Plain));
        log.Toggle(call);
        lines = log.BuildLines(width);
        Assert.StartsWith("      ╭─▸ Tool", lines[call.Row].Plain);
        Assert.DoesNotContain(lines, line => line.Plain.Contains("found"));
    }

    [Fact]
    public void Layout_LiveNestedThought_UsesSameCardBeforeAndAfterCommit()
    {
        var log = new TranscriptLog();
        log.Configure(new());
        log.SetActive(true);
        log.Add(TranscriptKind.Tool, "command", toolName: "bash", callId: "a");
        log.AppendLive(TranscriptKind.Thinking, "first line");
        log.BuildLines(78);
        log.AppendLive(TranscriptKind.Thinking, "\nsecond line");
        var live = log.BuildLines(78).Select(line => line.Plain).ToArray();
        Assert.Single(live, line => line.StartsWith("    ╭─▾ Thinking"));
        log.CommitLive();
        Assert.Equal(live, log.BuildLines(78).Select(line => line.Plain));
        log.Configure(new(Process: "off"));
        Assert.Single(log.BuildLines(78), line => line.Plain.StartsWith("  ╭─▾ Thinking"));
    }

    private static string Text(TranscriptLog log) => string.Join("\n", log.BuildLines(80).Select(line => line.Plain));
}
