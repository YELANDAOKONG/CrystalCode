using CrystalCode.Display.Cards;
using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;
using Spectre.Console;
using Xunit;

namespace CrystalCode.Display.Tests.Paint;

[Collection("Theme")]
public sealed class BackgroundTests : IDisposable
{
    public void Dispose() => Theme.Reset();

    [Fact]
    public void Assemble_FillsSurfacesAndKeepsTheSidebarSeparate()
    {
        Apply(new()
        {
            ["bg"] = "blue", ["statusBg"] = "red", ["composerBg"] = "default",
            ["sidebarBg"] = "green", ["cardBg"] = "yellow", ["selectedBg"] = "purple"
        });
        var regions = ShellLayout.Measure(true, 80, 24, 2, 3, 1, 1);
        var left = TranscriptScrollbar.Apply(Enumerable.Repeat(PaintLine.Blank, regions.TranscriptRows).ToArray(),
            regions.Width - regions.SidebarWidth, 0, 0);
        var transcript = SessionSidebar.Attach(left, [], regions.SidebarWidth, new(), false, true);
        var selected = PaintLine.Colored(Theme.Selected, "x");
        var frame = FrameRows.Assemble(regions, transcript, [], PaintLine.Colored(Theme.Chrome, "status"),
            [], new ComposerView([selected], 0, 0));
        var bottom = Cells(frame[regions.TranscriptRows - 1]);
        Assert.All(bottom.Take(80 - regions.SidebarWidth), color => Assert.Equal(Color.Blue, color));
        Assert.All(bottom.TakeLast(regions.SidebarWidth), color => Assert.Equal(Color.Green, color));
        Assert.All(Cells(frame[regions.StatusTop]), color => Assert.Equal(Color.Red, color));
        var composer = Cells(frame[regions.ComposerTop]);
        Assert.Equal(Color.Purple, composer[0]);
        Assert.All(composer.Skip(1), color => Assert.Equal(Color.Default, color));
        Assert.All(Cells(frame[^1]), color => Assert.Equal(Color.Default, color));
        var card = Cells(PanelLines.Create(TranscriptKind.User, "message", 80)[1]);
        Assert.Equal(Color.Blue, card[0]);
        Assert.All(card.Skip(2), color => Assert.Equal(Color.Yellow, color));
    }

    [Fact]
    public void ExplicitDefault_SurvivesWidgetAndMarkdownRendering()
    {
        Apply(new()
        {
            ["bg"] = "#000001", ["cardBg"] = "green", ["diffAddedBg"] = "default",
            ["diffAddedWord"] = "red", ["codeBg"] = "default"
        });
        var diff = DiffLines.Added("abc", "axc");
        var row = WidgetPaint.CardLines(new Markup(diff.Markup + "!"), 80).Single();
        var colors = Cells(row);
        Assert.Equal(Color.Default, colors[0]);
        Assert.Equal(Color.Red, colors[2]);
        Assert.Equal(Color.Green, colors[4]);
        Assert.Equal(new Color(0, 0, 1), colors[^1]);
        var code = MarkdownRenderer.Render("```\nabc\n```", 80).Single(line => line.Plain.Contains("abc", StringComparison.Ordinal));
        Assert.Equal(Color.Default, Cells(code)[4]);
        Assert.Equal(new Color(0, 0, 1), Cells(DiffLines.Removed("abc"))[0]);
    }

    [Fact]
    public void OmittedColorsInheritGlobalAndInvalidThemesDoNotChangeTheFrame()
    {
        Apply(new() { ["background"] = "blue", ["cardBg"] = "green", ["selectedBg"] = "default" });
        Assert.Equal("blue", Theme.CodeBg);
        Assert.Equal("blue", Theme.StatusBg);
        Assert.False(Theme.TryApply(new Dictionary<string, string> { ["sidebarBg"] = "bold red" }, out _));
        Assert.Equal(Color.Default, Cells(PaintLine.Colored(Theme.Selected, "x").WithBackground(Theme.CardBg))[0]);
        Assert.Equal(Color.Blue, Cells(PaintLine.Blank)[0]);
        Assert.True(Theme.TryUseBuiltIn("light"));
        Assert.Null(Theme.TransparencyMarker);
    }

    private static void Apply(Dictionary<string, string> colors) =>
        Assert.True(Theme.TryApply(colors, out var error), error);

    private static Color[] Cells(PaintLine line)
    {
        var row = FrameRow.Create(line, 80, FrameRow.CreateRaster(), Style.Parse(Theme.Bg).Foreground);
        Assert.Equal(80, row.CellCount());
        return row.Render(default!, 80).SelectMany(segment =>
            Enumerable.Repeat(segment.Style.Background, segment.CellCount())).ToArray();
    }
}
