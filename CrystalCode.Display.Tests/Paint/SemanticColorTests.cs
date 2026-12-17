using Spectre.Console;
using Xunit;

using CrystalCode.Display.Cards;
using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;


namespace CrystalCode.Display.Tests.Paint;

[Collection("Theme")]
public sealed class SemanticColorTests : IDisposable
{
    public void Dispose() => Theme.Reset();

    [Theory]
    [InlineData(TranscriptKind.User, "user")]
    [InlineData(TranscriptKind.Tool, "tool")]
    [InlineData(TranscriptKind.Error, "error")]
    [InlineData(TranscriptKind.Thinking, "thinking")]
    public void CardColors_ApplyToLiveAndCommittedRows(TranscriptKind kind, string role)
    {
        Apply(new() { ["cardBg"] = "blue", [role + "Bg"] = "red", [role + "Border"] = "yellow" });
        var log = new TranscriptLog();
        log.AppendLive(kind, "sample");
        var live = log.BuildLines(50).ToArray();
        Assert.Equal(Color.Yellow, At(live[0], 2).Foreground);
        Assert.Equal(Color.Red, At(live[1], 4).Background);
        log.CommitLive();
        var committed = log.BuildLines(50);
        Assert.Equal(Color.Yellow, At(committed[0], 2).Foreground);
        Assert.Equal(Color.Red, At(committed[1], 4).Background);
        Assert.Equal("blue", TranscriptCard.Background(TranscriptKind.Summary));
    }

    [Fact]
    public void Reload_RecolorsLiveRowsWithoutWaitingForAnotherDelta()
    {
        var log = new TranscriptLog();
        log.AppendLive(TranscriptKind.Thinking, "sample");
        Apply(new() { ["thinkingBg"] = "blue" });
        Assert.Equal(Color.Blue, At(log.BuildLines(50)[1], 4).Background);
        Apply(new() { ["thinkingBg"] = "yellow" });
        log.InvalidateCache();
        Assert.Equal(Color.Yellow, At(log.BuildLines(50)[1], 4).Background);
    }

    [Fact]
    public void Assistant_RespectsTransparentInlineCodeAndSelectionColors()
    {
        Apply(new()
        {
            ["bg"] = "green", ["assistant"] = "yellow", ["assistantBg"] = "blue",
            ["inlineCode"] = "red", ["inlineCodeBg"] = "default", ["selectionBg"] = "purple"
        });
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Assistant, "abc `xyz`");
        var row = Assert.Single(log.BuildLines(50));
        Assert.Equal(Color.Yellow, At(row, 2).Foreground);
        Assert.Equal(Color.Blue, At(row, 2).Background);
        Assert.Equal(Color.Red, At(row, 6).Foreground);
        Assert.Equal(Color.Default, At(row, 6).Background);
        var selected = row.Highlight(3, 7);
        Assert.Equal(Color.Purple, At(selected, 6).Background);
        Assert.Equal(Color.Default, At(selected, 7).Background);
        Assert.Equal(row.Plain, selected.Plain);
    }

    [Fact]
    public void Markdown_DoesNotChangeLinkTextOrBuiltInRendering()
    {
        const string Text = "> quote\n\n[docs](https://example.org) and https://example.org `code`";
        var before = MarkdownRenderer.RenderBuiltIn(Text, 16);
        Apply(new() { ["quote"] = "red", ["link"] = "green", ["inlineCode"] = "yellow" });
        var after = MarkdownRenderer.Render(Text, 16);
        Assert.Equal(before.Select(row => row.Plain), after.Select(row => row.Plain));
        Assert.Equal(before, MarkdownRenderer.RenderBuiltIn(Text, 16));
        Assert.Equal(Color.Red, At(after[0], 4).Foreground);
        Assert.Contains(after, row => row.Markup.Contains("[green]", StringComparison.Ordinal));
        Assert.Contains("[green]https://example.org[/]", MarkdownRenderer.InlineMarkup("https://example.org"), StringComparison.Ordinal);
    }

    [Fact]
    public void ComposerAndSidebar_KeepIndependentStyles()
    {
        Apply(new()
        {
            ["placeholder"] = "yellow", ["prompt"] = "red", ["composerBorder"] = "green",
            ["sidebarHeading"] = "purple", ["sidebarBorder"] = "blue"
        });
        var buffer = new ComposerBuffer { Placeholder = "sample" };
        var first = buffer.Project(50, 10).Lines[0];
        Assert.Contains("[red] > [/]", first.Markup, StringComparison.Ordinal);
        Assert.Contains("[yellow]sample[/]", first.Markup, StringComparison.Ordinal);
        buffer.ReplaceText(new string('a', 500));
        Assert.Equal(Color.Green, At(buffer.Project(50, 10).Lines[0], 0).Foreground);
        var sidebar = SessionSidebar.Attach([PaintLine.Blank], [], 32, new(), false, true);
        Assert.Equal(Color.Blue, At(sidebar[0], 1).Foreground);
        Assert.Contains("[purple]", sidebar[0].Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void ResultAndApproval_OverrideTheCardBackgroundIndependently()
    {
        Apply(new()
        {
            ["cardBg"] = "blue", ["resultBg"] = "yellow", ["resultBorder"] = "purple",
            ["approvalBg"] = "default", ["bg"] = "green"
        });
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Result, "done");
        var rows = log.BuildLines(50);
        Assert.Equal(Color.Purple, At(rows[0], 2).Foreground);
        Assert.Equal(Color.Yellow, At(rows[1], 4).Background);
        var approval = WidgetPaint.CardLines(new Markup("approval"), 50, TranscriptCard.Background(TranscriptKind.Approval));
        Assert.Equal(Color.Default, At(approval[0], 0).Background);
    }

    [Fact]
    public void InvalidCombinations_DoNotChangeTheActiveTheme()
    {
        Apply(new() { ["userBg"] = "yellow" });
        Assert.False(Theme.TryApply(new Dictionary<string, string> { ["toolBg"] = "bold red" }, out _));
        Assert.False(Theme.TryApply(new Dictionary<string, string>
        {
            ["inlineCode"] = "red on blue", ["inlineCodeBg"] = "green"
        }, out _));
        Assert.Equal("yellow", TranscriptCard.Background(TranscriptKind.User));
    }

    private static void Apply(Dictionary<string, string> colors) =>
        Assert.True(Theme.TryApply(colors, out var error), error);

    private static Style At(PaintLine line, int column)
    {
        var row = FrameRow.Create(line, 50, FrameRow.CreateRaster(), Style.Parse(Theme.Bg).Foreground);
        return row.Render(default!, 50).SelectMany(segment => Enumerable.Repeat(segment.Style, segment.CellCount())).ElementAt(column);
    }
}
