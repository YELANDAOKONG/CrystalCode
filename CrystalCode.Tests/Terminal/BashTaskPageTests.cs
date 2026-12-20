using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class BashTaskPageTests
{
    private static string Controls(IReadOnlyList<PaintLine> frame) =>
        frame[^2].Plain.Contains('╯') ? frame[^1].Plain : frame[^2].Plain + frame[^1].Plain;

    private static string LastOutputRow(IReadOnlyList<PaintLine> frame) =>
        frame[^2].Plain.Contains('╯') ? frame[^3].Plain : frame[^4].Plain;

    [Fact]
    public void Controls_UseOneRowExactlyWhenTheyFitAndReturnSpaceToOutput()
    {
        var task = Entry("task", 0);
        var page = new BashTaskPage(() => [task], (_, _, _) => null);
        page.Refresh(true);
        var wide = page.Paint(178, 24);
        Assert.Contains("Space Pause Follow", wide[^1].Plain);
        Assert.Contains("F10/B Show List", wide[^1].Plain);
        var exact = TextWidth.Measure(wide[^1].Plain);
        var fitted = page.Paint(exact, 24);
        Assert.Equal(wide[^1], fitted[^1]);
        Assert.Contains("╯", fitted[^2].Plain);
        var narrow = page.Paint(exact - 1, 24);
        Assert.Contains("Space Pause Follow", narrow[^2].Plain);
        Assert.Contains("F10/B Show List", narrow[^1].Plain);
        Assert.Contains("╯", narrow[^3].Plain);

        page.Handle(Key(ConsoleKey.S));
        var confirmation = page.Paint(80, 24);
        Assert.Contains("Stop task", confirmation[^1].Plain);
        Assert.Contains("N Cancel", confirmation[^1].Plain);
        Assert.Contains("╯", confirmation[^2].Plain);
    }

    private static BackgroundTaskSnapshot Entry(string id, int end) =>
        new(id, "echo [red] \u001b[31mhello", "/work", BackgroundTaskStatus.Running, null,
            DateTimeOffset.UtcNow, null, 0, end);

    private static InputKey Key(ConsoleKey key) => new(key, '\0', ConsoleModifiers.None);

    [Theory]
    [InlineData(80)]
    [InlineData(120)]
    public void Paint_FollowsPausesAndKeepsSelection(int width)
    {
        var text = string.Join("\n", Enumerable.Range(0, 100)) + "\n\u001b[31mready";
        var tasks = new List<BackgroundTaskSnapshot> { Entry("first", text.Length) };
        var page = new BashTaskPage(() => tasks.ToArray(), (_, offset, limit) =>
            new BackgroundTaskLog(text.Substring(offset, limit), offset + limit, false, false));
        page.Refresh(true);
        var frame = page.Paint(width, 24);
        Assert.Contains(frame, line => line.Plain.Contains("ready"));
        Assert.Contains("S Stop", Controls(frame));
        Assert.Contains("C Copy Log", Controls(frame));
        Assert.Contains("Space Pause Follow", Controls(frame));
        Assert.All(frame, line =>
        {
            Assert.True(TextWidth.Measure(line.Plain) <= width);
            Assert.DoesNotContain("\u001b", line.Markup, StringComparison.Ordinal);
        });
        page.Handle(Key(ConsoleKey.Spacebar));
        page.Handle(Key(ConsoleKey.Home));
        text += "\nnew output";
        tasks[0] = tasks[0] with { LogEndOffset = text.Length };
        tasks.Insert(0, Entry("second", 0));
        page.Refresh(true);
        Assert.False(page.Following);
        Assert.DoesNotContain(page.Paint(width, 24), line => line.Plain.Contains("new output"));
        page.Handle(Key(ConsoleKey.End));
        Assert.False(page.Following);
        Assert.Contains(page.Paint(width, 24), line => line.Plain.Contains("new output"));
        page.Handle(Key(ConsoleKey.C));
        Assert.EndsWith("ready\nnew output", page.Copy);
        page.Handle(Key(ConsoleKey.UpArrow));
        var multiple = page.Paint(width, 24);
        Assert.Contains(multiple, line => line.Plain.Contains("second"));
        Assert.Contains(multiple, line => line.Plain.Contains("› "));
        Assert.All(multiple, line => Assert.True(TextWidth.Measure(line.Plain) <= width));
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(100, 24)]
    [InlineData(178, 44)]
    public void OutputCard_SeparatesMetadataTracksScrollAndStopsActivity(int width, int height)
    {
        var text = string.Join("\n", Enumerable.Range(1, 150).Select(i => $"line {i}"));
        var task = Entry("test", text.Length) with { Command = "echo " + new string('x', 200) + " final" };
        var page = new BashTaskPage(() => [task], (_, offset, limit) =>
            new BackgroundTaskLog(text.Substring(offset, limit), offset + limit, false, false));
        page.Refresh(true);
        var live = page.Paint(width, height);
        Assert.Contains(live, row => row.Plain.Contains("━━━"));
        Assert.Contains(live, row => row.Plain.StartsWith(" ╭─ Output · Following", StringComparison.Ordinal));
        Assert.DoesNotContain(live, row => row.Plain.Contains("› "));
        Assert.Contains("line 150", LastOutputRow(live));
        Assert.Contains("┃", LastOutputRow(live));
        Assert.Contains(live, line => line.Plain.Contains("╯"));
        Assert.Contains("Home Top", live[^1].Plain);
        Assert.Contains("End Live", live[^1].Plain);
        Assert.DoesNotContain("T Top", live[^1].Plain);
        Assert.DoesNotContain("L Live", live[^1].Plain);

        page.Handle(Key(ConsoleKey.T));
        Assert.True(page.Following);
        page.Handle(Key(ConsoleKey.Spacebar));
        var paused = page.Paint(width, height).Select(line => line.Plain).ToArray();
        var border = Array.FindIndex(paused, line => line.Contains("╭─ Output · Paused"));
        Assert.True(border > 0);
        Assert.Contains(paused[..border], line => line.Contains("final"));
        Assert.Contains("line 1", paused[border + 1]);
        Assert.Contains("┃", paused[border + 1]);
        Assert.DoesNotContain(paused[border..], line => line.Contains("/work"));
        Assert.All(paused, line => Assert.True(TextWidth.Measure(line) <= width));

        task = task with { Status = BackgroundTaskStatus.Exited, ExitCode = 0, FinishedUtc = DateTimeOffset.UtcNow };
        page.Refresh(true);
        page.Handle(Key(ConsoleKey.L));
        var finished = page.Paint(width, height);
        Assert.False(page.Following);
        Assert.DoesNotContain(finished, row => row.Plain.Contains("Following") || row.Plain.Contains("Paused"));
        Assert.DoesNotContain("S Stop", Controls(finished));
        Assert.DoesNotContain("Space", Controls(finished));
        Assert.Contains("End Bottom", finished[^1].Plain);
        Assert.DoesNotContain(finished, row => row.Plain.Contains("━━━"));
        Assert.Contains(finished, row => row.Plain.Contains("Exit 0"));
        Assert.Contains("line 150", LastOutputRow(finished));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(120)]
    public void Scrolling_DoesNotToggleFollowOrSnapBackOnRepaint(int width)
    {
        var text = string.Join("\n", Enumerable.Range(1, 100).Select(n => $"row {n}"));
        var page = new BashTaskPage(() => [Entry("task", text.Length)],
            (_, offset, limit) => new BackgroundTaskLog(text.Substring(offset, limit), offset + limit, false, false));
        page.Refresh(true);
        page.Paint(width, 24);
        page.Handle(new InputWheel(3));
        Assert.Contains("row 97", LastOutputRow(page.Paint(width, 24)));
        page.Refresh(true);
        Assert.Contains("row 97", LastOutputRow(page.Paint(width, 24)));
        page.Handle(Key(ConsoleKey.PageUp));
        page.Handle(Key(ConsoleKey.PageDown));
        Assert.True(page.Following);
        Assert.Contains("row 97", LastOutputRow(page.Paint(width, 24)));
        text += "\nrow 101";
        page.Refresh(true);
        Assert.Contains("row 101", LastOutputRow(page.Paint(width, 24)));

        page.Handle(new InputWheel(3));
        page.Handle(Key(ConsoleKey.Spacebar));
        Assert.False(page.Following);
        Assert.Contains("row 98", LastOutputRow(page.Paint(width, 24)));
        page.Handle(new InputWheel(-20));
        text += "\nrow 102";
        page.Refresh(true);
        Assert.Contains("row 101", LastOutputRow(page.Paint(width, 24)));
        page.Handle(Key(ConsoleKey.L));
        Assert.Contains("row 102", LastOutputRow(page.Paint(width, 24)));
        Assert.False(page.Following);
        text += "\nrow 103";
        page.Refresh(true);
        page.Handle(new InputWheel(2));
        Assert.Contains("row 100", LastOutputRow(page.Paint(width, 24)));
        page.Handle(Key(ConsoleKey.Spacebar));
        Assert.True(page.Following);
        Assert.Contains("row 103", LastOutputRow(page.Paint(width, 24)));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(120)]
    public async Task SidebarOverride_PersistsAcrossTaskChangesAndReopening(int width)
    {
        using var renderer = new SessionRenderer();
        var tasks = new List<BackgroundTaskSnapshot> { Entry("one", 0) };
        renderer.CreateBashPage = () => new BashTaskPage(() => tasks.ToArray(), (_, _, _) => null);
        async Task SendAsync(ConsoleKeyInfo value) =>
            Assert.Null(await renderer.DispatchBurstAsync([value], _ => false, default, checkSize: false));
        var shortcut = new ConsoleKeyInfo('\u0002', ConsoleKey.B, false, false, true);
        await SendAsync(shortcut);
        var page = Assert.IsType<BashTaskPage>(renderer.BashPage);
        Assert.Contains("B Show List", page.Paint(width, 24)[^1].Plain);
        await SendAsync(Key(ConsoleKey.F10).ToConsoleKeyInfo());
        Assert.Contains(page.Paint(width, 24), row => row.Plain.Contains("› "));
        await SendAsync(new ConsoleKeyInfo('b', ConsoleKey.B, false, false, false));
        tasks.Add(Entry("two", 0));
        page.Refresh(true);
        Assert.DoesNotContain(page.Paint(width, 24), row => row.Plain.Contains("› "));
        await SendAsync(Key(ConsoleKey.DownArrow).ToConsoleKeyInfo());
        Assert.Contains(page.Paint(width, 24), row => row.Plain.Contains("two"));
        await SendAsync(shortcut);
        await SendAsync(shortcut);
        page = Assert.IsType<BashTaskPage>(renderer.BashPage);
        Assert.DoesNotContain(page.Paint(width, 24), row => row.Plain.Contains("› "));
        await SendAsync(Key(ConsoleKey.F10).ToConsoleKeyInfo());
        Assert.Contains("B Hide List", page.Paint(width, 24)[^1].Plain);
    }

    [Theory]
    [InlineData((ConsoleKey)0)]
    [InlineData(ConsoleKey.Spacebar)]
    public async Task Space_TogglesFollowWhenReadingLiveOutput(ConsoleKey key)
    {
        using var renderer = new SessionRenderer();
        var text = "first";
        renderer.CreateBashPage = () => new BashTaskPage(() => [Entry("one", text.Length)],
            (_, offset, limit) => new BackgroundTaskLog(text.Substring(offset, limit), offset + limit, false, false));
        async Task SendAsync(ConsoleKeyInfo value) =>
            Assert.Null(await renderer.DispatchBurstAsync([value], _ => false, default, checkSize: false));
        await SendAsync(new ConsoleKeyInfo('\u0002', ConsoleKey.B, false, false, true));
        var page = Assert.IsType<BashTaskPage>(renderer.BashPage);
        page.Paint(100, 24);
        var space = new ConsoleKeyInfo(' ', key, false, false, false);
        await SendAsync(space);
        Assert.False(page.Following);
        Assert.Contains("Space Resume Follow", Controls(page.Paint(100, 24)));
        page.Handle(Key(ConsoleKey.DownArrow));
        Assert.False(page.Following);
        text += "\nsecond";
        page.Refresh(true);
        Assert.DoesNotContain(page.Paint(100, 24), row => row.Plain.Contains("second"));
        await SendAsync(space);
        Assert.True(page.Following);
        Assert.Contains(page.Paint(100, 24), row => row.Plain.Contains("second"));
    }

    [Theory]
    [InlineData(100, 32)]
    [InlineData(178, 33)]
    public void Sidebar_DividerSpansDetailsOnlyWhenVisible(int width, int column)
    {
        var task = Entry("job", 0) with { Command = new string('x', width) };
        var page = new BashTaskPage(() => [task], (_, _, _) => null);
        page.Refresh(true);
        page.Handle(Key(ConsoleKey.B));
        var frame = page.Paint(width, 24);
        Assert.All(frame.Skip(2).TakeWhile(line => !line.Plain.Contains("S Stop")), line =>
        {
            Assert.Equal('│', line.Plain[column]);
            Assert.Equal(' ', line.Plain[column - 1]);
            Assert.True(TextWidth.Measure(line.Plain) <= width);
        });
        Assert.DoesNotContain("│", Controls(frame));
        Assert.DoesNotContain("│", page.Paint(80, 24)[2].Plain);
        page.Handle(Key(ConsoleKey.F10));
        Assert.DoesNotContain("│", page.Paint(width, 24)[2].Plain);
    }

    [Fact]
    public void CompletionWhilePaused_RetainsPositionAndMakesFinalOutputAvailable()
    {
        var text = string.Join("\n", Enumerable.Range(0, 50));
        var task = Entry("job", text.Length);
        var page = new BashTaskPage(() => [task], (_, offset, limit) =>
            new BackgroundTaskLog(text.Substring(offset, limit), offset + limit, false, false));
        page.Refresh(true);
        page.Paint(80, 24);
        page.Handle(Key(ConsoleKey.Home));
        page.Handle(Key(ConsoleKey.Spacebar));
        page.Handle(Key(ConsoleKey.S));
        text += "\nfinal output";
        task = task with { Status = BackgroundTaskStatus.Exited, ExitCode = 0, LogEndOffset = text.Length };
        page.Refresh(true);
        page.Handle(Key(ConsoleKey.Y));
        Assert.Null(page.StopId);
        page.Handle(Key(ConsoleKey.Spacebar));
        var frame = page.Paint(80, 24);
        Assert.DoesNotContain(frame, line => line.Plain.Contains("final output"));
        Assert.Contains("Home Top", frame[^1].Plain);
        page.Handle(Key(ConsoleKey.End));
        Assert.Contains(page.Paint(80, 24), line => line.Plain.Contains("final output"));
    }

    [Fact]
    public async Task ControlB_ConfirmsOnlySelectedTaskAndReturnsToComposer()
    {
        using var renderer = new SessionRenderer();
        string? stopped = null;
        renderer.CreateBashPage = () => new BashTaskPage(() => [Entry("one", 0), Entry("two", 0)], (_, _, _) => null);
        renderer.StopBashAsync = (id, _) =>
        {
            stopped = id;
            return Task.FromResult(true);
        };
        async Task Press(ConsoleKey key) =>
            Assert.Null(await renderer.DispatchBurstAsync([Key(key).ToConsoleKeyInfo()], _ => false, default, checkSize: false));
        var shortcut = new ConsoleKeyInfo('\u0002', ConsoleKey.B, false, false, true);
        Assert.Null(await renderer.DispatchBurstAsync([shortcut], _ => false, default, checkSize: false));
        Assert.NotNull(renderer.BashPage);
        Assert.Null(await renderer.DispatchBurstAsync([shortcut], _ => false, default, checkSize: false));
        Assert.Null(renderer.BashPage);
        Assert.Null(await renderer.DispatchBurstAsync([shortcut], _ => false, default, checkSize: false));
        await Press(ConsoleKey.DownArrow);
        await Press(ConsoleKey.S);
        await Press(ConsoleKey.N);
        Assert.Null(stopped);
        await Press(ConsoleKey.S);
        await Press(ConsoleKey.Y);
        Assert.Equal("two", stopped);
        await Press(ConsoleKey.Escape);
        Assert.Null(renderer.BashPage);
    }
}
