using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class BashTaskPageTests
{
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
        Assert.Contains("S Stop", frame[^2].Plain);
        Assert.Contains("C Copy Log", frame[^2].Plain);
        Assert.Contains("Space Pause/Resume", frame[^1].Plain);
        Assert.All(frame, line =>
        {
            Assert.True(TextWidth.Measure(line.Plain) <= width);
            Assert.DoesNotContain("\u001b", line.Markup, StringComparison.Ordinal);
        });
        page.Handle(Key(ConsoleKey.Home));
        text += "\nnew output";
        tasks[0] = tasks[0] with { LogEndOffset = text.Length };
        tasks.Insert(0, Entry("second", 0));
        page.Refresh(true);
        Assert.False(page.Following);
        Assert.DoesNotContain(page.Paint(width, 24), line => line.Plain.Contains("new output"));
        page.Handle(Key(ConsoleKey.End));
        Assert.Contains(page.Paint(width, 24), line => line.Plain.Contains("new output"));
        page.Handle(Key(ConsoleKey.C));
        Assert.EndsWith("ready\nnew output", page.Copy);
        page.Handle(Key(ConsoleKey.UpArrow));
        Assert.Contains(page.Paint(width, 24), line => line.Plain.Contains("second"));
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
