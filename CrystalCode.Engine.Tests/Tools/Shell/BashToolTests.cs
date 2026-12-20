using Crystal.Tools;

using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Shell;

public sealed class BashToolTests
{
    [Fact]
    public async Task Preview_ShowsPartialOutputUntilExit_WithoutChangingResult()
    {
        using var root = new TemporaryWorkspace();
        var workspace = new Workspace(root.Path);
        using var registry = new BackgroundTaskRegistry(workspace);
        var tool = new BashTool(workspace, 10) { Registry = registry };
        var running = tool.InvokeAsync(JsonToolCall("call", BashTool.ToolName,
            """{"command":"printf ready >&2; while [ ! -f release ]; do sleep 0.05; done; printf done"}"""));
        try
        {
            for (var index = 0; index < 250 && registry.Previews().SingleOrDefault()?.Text != "ready"; index++)
            {
                await Task.Delay(20);
            }
            Assert.Equal(new BashPreview("call", false, "ready"), Assert.Single(registry.Previews()));
        }
        finally
        {
            File.WriteAllText(Path.Combine(root.Path, "release"), "");
        }
        Assert.Equal("exit 0\ndone\nready", (await running).Text);
        Assert.Empty(registry.Previews());
    }

    [Fact]
    public void Preview_RetainsOnlyTail()
    {
        using var output = new ForegroundOutput("call", _ => { });
        output.Append(new string('x', BashPreview.Capacity));
        output.Append("end");
        Assert.Equal(BashPreview.Capacity, output.Snapshot().Text.Length);
        Assert.EndsWith("end", output.Snapshot().Text);
    }

    [Fact]
    public async Task InvokeAsync_RunsCommandInWorkspaceRoot()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "note.txt"), "hello");
        var tool = new BashTool(new Workspace(root.Path));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"cat note.txt"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.StartsWith("exit 0", output.Text);
        Assert.Contains("hello", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_EmptyCommand_Fails()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":""}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("Arguments must include a command string.", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_ClosesStandardInputSoReadersSeeEndOfInput()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path), timeoutSeconds: 10);

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"if [ -t 0 ]; then echo tty; fi; cat; echo done"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("exit 0\ndone", output.Text.TrimEnd());
    }

    [Fact]
    public async Task InvokeAsync_DetachesFromTheControllingTerminal()
    {
        using var root = new TemporaryWorkspace();
        Assert.True(BashProcess.CreateStartInfo(root.Path, ":").StartDetached);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var tool = new BashTool(new Workspace(root.Path), timeoutSeconds: 10);

        var output = await tool.InvokeAsync(
            JsonToolCall(
                "1",
                BashTool.ToolName,
                """{"command":"if ( : </dev/tty ) 2>/dev/null; then exit 1; fi; printf 'stdout\\n'; printf 'stderr\\n' >&2"}"""));

        Assert.True(output.Status == ToolResultStatus.Success, output.Text);
        Assert.Contains("stdout", output.Text);
        Assert.Contains("stderr", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_ReportsNonZeroExit()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"exit 7"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.StartsWith("exit 7", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_TimesOutWhenTheCommandExceedsTheLimit()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path), timeoutSeconds: 1);

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"sleep 30"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Contains("timed out after 1 second", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_UnlimitedTimeoutRunsTheCommand()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path), timeoutSeconds: null);

        var output = await tool.InvokeAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"sleep 0.2"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Contains("no per-command timeout", tool.Definition.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_CancelStopsTheProcess()
    {
        using var root = new TemporaryWorkspace();
        var tool = new BashTool(new Workspace(root.Path), timeoutSeconds: null);
        using var cancellation = new CancellationTokenSource();
        var running = tool.InvokeAsync(
            JsonToolCall(
                "1",
                BashTool.ToolName,
                """{"command":"(while (( SECONDS < 45 )); do printf x >> beat.txt; done) & wait"}"""),
            cancellation.Token).AsTask();

        var beat = Path.Combine(root.Path, "beat.txt");
        await ShellHeartbeat.WaitUntilWritingAsync(beat);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await ShellHeartbeat.AssertStoppedAsync(beat);
    }
}
