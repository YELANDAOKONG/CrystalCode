using CrystalCode.Display.Cards;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using Xunit;

namespace CrystalCode.Display.Tests.Cards;

public sealed class SessionSidebarTests
{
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
            SessionCacheHitRate = 72.5m, SessionCacheRead = "10k Cache Read"
        };
        var left = Enumerable.Repeat(PaintLine.Blank, 16).ToArray();
        var pages = Enumerable.Range(0, 4).SelectMany(page =>
            SessionSidebar.Attach(left, [], 28, 4, chrome, true, true, page)).ToArray();
        var text = string.Join("\n", pages.Select(row => row.Plain));
        Assert.Matches(@"Todos   Session +1/\d+$", pages[0].Plain);
        Assert.Matches(@"Todos   Session +2/\d+$", pages[16].Plain);
        Assert.DoesNotContain("Shift+F12", text);
        Assert.Contains("Tier:     Priority", text);
        Assert.Contains("Input:    47.8k", text);
        Assert.Contains("Output:   711", text);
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
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 30).ToArray(), [], 44, 4, chrome, true, true);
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
            [new("~", new string('界', 20)), new("x", "[test]"), new(" ", "later")], 32, 2, new(), false, true);
        Assert.Contains("1/3", rows[2].Plain);
        Assert.Contains("[~]", rows[4].Plain);
        Assert.Contains("界", rows[5].Plain);
        Assert.Contains("[x] [test]", rows[7].Plain);
        Assert.Contains("+1 more", rows[8].Plain);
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
        var rows = SessionSidebar.Attach(left, [], 28, 4, new() { Model = "[test]" }, session, true);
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

    [Fact]
    public void Attach_ShortViewportReservesOverflowRow()
    {
        var rows = SessionSidebar.Attach(Enumerable.Repeat(PaintLine.Blank, 5).ToArray(),
            [new("~", new string('a', 100)), new(" ", "second"), new(" ", "third")], 32, 4, new(), false, true);
        Assert.Contains("[~]", rows[3].Plain);
        Assert.Contains("+2 more", rows[4].Plain);
    }
}
