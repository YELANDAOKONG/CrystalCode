using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

using Xunit;

namespace CrystalCode.Display.Tests.Shell;

public sealed class ResumePickerTests
{
    [Theory]
    [InlineData("compact", 8, 2)]
    [InlineData("comfortable", 6, 3)]
    [InlineData("spacious", 4, 4)]
    public void Density_ControlsSpacingAndWorkspaceRow(string density, int visible, int stride)
    {
        var picker = new ResumePicker(Sessions(20), null, true) { Density = density };
        var frame = picker.Paint(80, 24);
        Assert.Equal(visible, picker.VisibleProbeIds.Count);
        Assert.Contains("Fix 0", frame[5].Plain);
        Assert.Contains("Fix 1", frame[5 + stride].Plain);
        Assert.Contains("/tmp/work", frame[density == "spacious" ? 6 : 5].Plain);
        Assert.Equal("Older", frame[4].Plain.Trim(' ', '│', '┃'));
    }

    [Fact]
    public void DateHeadings_PreserveFullIdSearchAndVisibleLockProbes()
    {
        var today = new DateTimeOffset(DateTime.Today.AddHours(12));
        var options = Sessions(10).Select((item, i) => item with
        {
            Id = $"12345678-extra-{i}",
            UpdatedUtc = today.AddDays(i < 2 ? -i : -10)
        }).ToArray();
        var picker = new ResumePicker(options, null, false);
        var frame = picker.Paint(80, 24);
        Assert.Contains(frame, line => line.Plain.StartsWith("Today"));
        Assert.Contains(frame, line => line.Plain.StartsWith("Yesterday"));
        Assert.Contains(frame, line => line.Plain.StartsWith("Older"));
        Assert.Contains(frame, line => line.Plain.Contains("12345678"));
        Assert.DoesNotContain(frame, line => line.Plain.Contains("-extra-"));
        Assert.Equal(5, picker.VisibleProbeIds.Count);
        picker.Handle(Key(ConsoleKey.PageDown));
        frame = picker.Paint(80, 24);
        Assert.Contains(frame, line => line.Plain.StartsWith("> Fix 5"));
        Assert.Contains(options[5].Id, picker.VisibleProbeIds);
        picker.Handle(new InputPaste(options[8].Id));
        picker.Paint(80, 24);
        Assert.Equal([options[8].Id], picker.VisibleProbeIds);
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal(options[8].Id, picker.ChosenId);
    }

    [Fact]
    public void VisibleLocks_HighlightBothStatesAndBlockActionsUntilReleased()
    {
        var picker = new ResumePicker(Sessions(1000), "id1", false);
        picker.Paint(80, 9);
        Assert.Equal(["id0"], picker.VisibleProbeIds);
        Assert.True(picker.UpdateLocks(["id0", "id1"]));
        var frame = picker.Paint(24, 9);
        Assert.Contains($"[bold {Theme.Warning}]  [[Locked]] [/]", frame[5].Markup);
        Assert.Contains($"[bold {Theme.Ok}]  [[Current]] [/]", frame[7].Markup);
        Assert.StartsWith("  [Locked] id0", frame[5].Plain);
        Assert.StartsWith("  [Current] id1", frame[7].Plain);
        Assert.Contains("Session in use", frame[^1].Plain);
        picker.Handle(Key(ConsoleKey.RightArrow));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Null(picker.PendingMove);
        Assert.False(picker.Closed);

        picker.Handle(Key(ConsoleKey.DownArrow));
        picker.Handle(Key(ConsoleKey.RightArrow));
        Assert.Contains("Move to", picker.Paint(80, 9)[3].Plain);
        picker.Handle(Key(ConsoleKey.Escape));
        picker.Handle(Key(ConsoleKey.UpArrow));
        Assert.True(picker.UpdateLocks([]));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal("id0", picker.ChosenId);
    }

    [Fact]
    public void LockDuringMove_CancelsTheDestinationAndScrollChangesProbes()
    {
        var picker = new ResumePicker(Sessions(10), null, false);
        picker.Paint(80, 9);
        picker.Handle(Key(ConsoleKey.RightArrow));
        picker.UpdateLocks(["id0"]);
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Null(picker.PendingMove);
        picker.Handle(Key(ConsoleKey.PageDown));
        picker.Paint(80, 9);
        Assert.Equal(["id1", "id2"], picker.VisibleProbeIds);
        picker.Handle(new InputPaste("id8"));
        picker.Paint(80, 9);
        Assert.Equal(["id8"], picker.VisibleProbeIds);
    }

    [Fact]
    public void Tab_HighlightsAndBracketsOnlyTheActiveFilter()
    {
        var picker = new ResumePicker(Sessions(2), null, false);
        foreach (var label in new[] { "[Interactive 2]", "[Automation 0]", "[Archived 0]", "[All 2]", "[Interactive 2]" })
        {
            var tabs = picker.Paint(80, 24)[1];
            Assert.Contains(PaintLine.Colored(Theme.Selected, label).Markup, tabs.Markup);
            Assert.Equal("Tab: Interactive 2 Automation 0 Archived 0 All 2",
                string.Join(" ", tabs.Plain.Replace("[", "").Replace("]", "").Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            Assert.Equal("Tab: " + label, picker.Paint(20, 10)[1].Plain);
            picker.Handle(Key(ConsoleKey.Tab));
        }
    }

    [Fact]
    public void AutomationOnly_TabKeepsSearchAndMoveUpdatesTheFilteredList()
    {
        var options = Sessions(2).Select(item => item with
        {
            Group = ResumeGroup.Automation,
            DefaultGroup = ResumeGroup.Automation
        }).ToArray();
        var picker = new ResumePicker(options, null, false);
        picker.Handle(new InputPaste("id1"));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.False(picker.Closed);
        picker.Handle(Key(ConsoleKey.Tab));
        picker.Handle(Key(ConsoleKey.RightArrow));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal("id1", picker.PendingMove?.Id);
        Assert.Equal(ResumeGroup.Interactive, picker.PendingMove?.Destination);
        picker.CompleteMove(null);
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.False(picker.Closed);
        picker.Handle(Key(ConsoleKey.Tab));
        picker.Handle(Key(ConsoleKey.Tab));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal("id1", picker.ChosenId);
    }

    [Fact]
    public void Archived_CanBeResumedOrMovedBackToDefault()
    {
        var picker = new ResumePicker(Sessions(1), null, false);
        picker.Handle(Key(ConsoleKey.RightArrow));
        picker.Handle(Key(ConsoleKey.Tab));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal(ResumeGroup.Archived, picker.PendingMove?.Destination);
        picker.CompleteMove(null);
        Assert.Contains("[Interactive 0]", picker.Paint(80, 24)[1].Plain);
        picker.Handle(Key(ConsoleKey.Tab));
        picker.Handle(Key(ConsoleKey.Tab));
        Assert.Contains("[Archived 1]", picker.Paint(80, 24)[1].Plain);
        picker.Handle(Key(ConsoleKey.RightArrow));
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.True(picker.PendingMove is { Destination: null });
        picker.CompleteMove(null);
        Assert.Contains("[Archived 0]", picker.Paint(80, 24)[1].Plain);

        var archived = new ResumePicker([Sessions(1)[0] with { Group = ResumeGroup.Archived }], null, false);
        archived.Handle(Key(ConsoleKey.Tab));
        archived.Handle(Key(ConsoleKey.Tab));
        archived.Handle(Key(ConsoleKey.Enter));
        Assert.Equal("id0", archived.ChosenId);
    }

    [Theory]
    [InlineData("FIX")]
    [InlineData("first message")]
    [InlineData("beta")]
    [InlineData("newest")]
    public void Search_PreservesUpdateOrderAndMatchesTitlePreviewWorkspaceAndId(string query)
    {
        ResumeOption[] sessions =
        [
            new("newest", "Fix parser", "First message", "/tmp/beta", null, 2),
            new("older", "Fix tests", "First message", "/tmp/beta", null, 1),
            new("oldest", "Review", "Other message", "/tmp/alpha", null, 1)
        ];
        var picker = new ResumePicker(sessions, null, listWorkspace: false);

        picker.Handle(new InputPaste(query));
        picker.Handle(Key(ConsoleKey.Enter));

        Assert.Equal("newest", picker.ChosenId);
    }

    [Theory]
    [InlineData(80, 24, 6)]
    [InlineData(120, 40, 11)]
    public void Paint_FillsTheFrameAndShowsTheScrollbarOnlyWhenNeeded(int width, int height, int visible)
    {
        var few = new ResumePicker(Sessions(visible), null, listWorkspace: false);
        var many = new ResumePicker(Sessions(40), "id0", listWorkspace: true);

        var frame = many.Paint(width, height);

        Assert.Equal(height, frame.Count);
        Assert.Equal(visible, frame.Count(IsSessionTitle));
        Assert.Contains(frame, line => line.Plain.Contains('┃'));
        Assert.DoesNotContain(few.Paint(width, height), line => line.Plain.Contains('┃'));
        Assert.Contains(frame, line => line.Plain.Contains("/tmp/work", StringComparison.Ordinal));
        Assert.Contains(frame, line => line.Plain.Contains("id0", StringComparison.Ordinal)
            && line.Plain.Contains("[Current]", StringComparison.Ordinal));
        Assert.All(frame, line => Assert.InRange(TextWidth.Measure(line.Plain), 0, width));
    }

    [Fact]
    public void Wheel_ScrollsBothWaysAndKeepsTheSelectedSessionVisibleThroughResize()
    {
        var picker = new ResumePicker(Sessions(40), null, listWorkspace: false);
        picker.Paint(80, 24);

        picker.Handle(new InputWheel(-InputWheel.LineStep));
        picker.Handle(new InputWheel(-InputWheel.LineStep));
        picker.Handle(new InputWheel(InputWheel.LineStep));
        var frame = picker.Paint(80, 24);

        Assert.StartsWith("  Fix 3", frame.First(IsSessionTitle).Plain);
        Assert.Contains(frame, line => line.Plain.StartsWith("> Fix 6 ", StringComparison.Ordinal));
        frame = picker.Paint(80, 10);
        Assert.StartsWith("> Fix 6", frame.Last(IsSessionTitle).Plain);
        picker.Handle(Key(ConsoleKey.Enter));
        Assert.Equal("id6", picker.ChosenId);
    }

    [Fact]
    public void PageDown_MovesTheSelectionByTheVisibleListSize()
    {
        var picker = new ResumePicker(Sessions(40), null, listWorkspace: false);
        picker.Paint(80, 24);

        picker.Handle(Key(ConsoleKey.PageDown));
        picker.Handle(Key(ConsoleKey.Enter));

        Assert.Equal("id6", picker.ChosenId);
    }

    [Fact]
    public void NoMatches_EnterKeepsThePickerOpenAndEscapeDismissesIt()
    {
        var picker = new ResumePicker(Sessions(40), null, listWorkspace: false);
        picker.Paint(80, 24);
        picker.Handle(new InputPaste("missing"));

        picker.Handle(new InputWheel(-InputWheel.LineStep));
        picker.Handle(Key(ConsoleKey.Enter));

        Assert.False(picker.Closed);
        Assert.Contains(picker.Paint(80, 24), line => line.Plain == "No matching sessions");

        picker.Handle(Key(ConsoleKey.Escape));

        Assert.True(picker.Closed);
        Assert.Null(picker.ChosenId);
    }

    private static bool IsSessionTitle(PaintLine line) =>
        line.Plain.StartsWith("  Fix ", StringComparison.Ordinal)
        || line.Plain.StartsWith("> Fix ", StringComparison.Ordinal);

    private static ResumeOption[] Sessions(int count) =>
        Enumerable.Range(0, count)
            .Select(i => new ResumeOption($"id{i}", $"Fix {i}", "First message", "/tmp/work", null, 1))
            .ToArray();

    private static InputKey Key(ConsoleKey key) => new(key, '\0', ConsoleModifiers.None);
}
