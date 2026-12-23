using Crystal.Tools;

using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Shell;

public sealed class BackgroundBashToolTests
{
    [Fact]
    public async Task ConfirmedStop_TargetsOnlyTheActiveBackgroundTask()
    {
        using var root = new TemporaryWorkspace();
        using var registry = new BackgroundTaskRegistry(new Workspace(root.Path));
        Assert.True(registry.TryStart("sleep 30", out var task, out _));
        Assert.Empty(registry.Previews(includeBackground: false));
        Assert.False(await registry.StopConfirmedAsync("unknown", default));
        Assert.True(await registry.StopConfirmedAsync(task.TaskId, default));
        Assert.Equal(BackgroundTaskStatus.Stopped, Assert.Single(registry.List()).Status);
        Assert.False(await registry.StopConfirmedAsync(task.TaskId, default));
    }

    [Fact]
    public async Task StartStatusAndLogs_ReportTaskLifecycle()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);
        var start = new BackgroundBashStartTool(registry);

        var started = await start.InvokeAsync(
            JsonToolCall(
                "1",
                BackgroundBashStartTool.ToolName,
                """{"command":"cat; printf 'ready\\n'; printf 'diagnostic\\n' >&2"}"""));

        Assert.Equal(ToolResultStatus.Success, started.Status);
        var taskId = ReadValue(started.Text, "task_id");
        var status = new BackgroundBashStatusTool(registry);
        var logs = new BackgroundBashLogsTool(registry);

        var statusOutput = await WaitForStatusAsync(status, taskId, BackgroundTaskStatus.Exited);
        Assert.Contains("exit_code: 0", statusOutput.Text, StringComparison.Ordinal);

        var logsOutput = await logs.InvokeAsync(
            JsonToolCall(
                "2",
                BackgroundBashLogsTool.ToolName,
                $$"""{"taskId":"{{taskId}}","limit":100}"""));

        Assert.Equal(ToolResultStatus.Success, logsOutput.Status);
        Assert.Contains("ready", logsOutput.Text, StringComparison.Ordinal);
        Assert.Contains("diagnostic", logsOutput.Text, StringComparison.Ordinal);
        Assert.Contains("next_offset:", logsOutput.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_TerminatesRunningTask()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);
        var start = new BackgroundBashStartTool(registry);
        var stop = new BackgroundBashStopTool(registry);
        var started = await start.InvokeAsync(
            JsonToolCall(
                "1",
                BackgroundBashStartTool.ToolName,
                """{"command":"(while (( SECONDS < 45 )); do printf x >> beat.txt; done) & wait"}"""));
        var taskId = ReadValue(started.Text, "task_id");
        var beat = Path.Combine(root.Path, "beat.txt");
        await ShellHeartbeat.WaitUntilWritingAsync(beat);
        var preview = Assert.Single(registry.Previews());
        Assert.True(preview.Background);
        Assert.Equal(taskId, preview.Id);
        var stopped = await stop.InvokeAsync(
            JsonToolCall(
                "2",
                BackgroundBashStopTool.ToolName,
                $$"""{"taskId":"{{taskId}}"}"""));

        Assert.Equal(ToolResultStatus.Success, stopped.Status);
        Assert.Contains("status: Stopped", stopped.Text, StringComparison.Ordinal);
        await ShellHeartbeat.AssertStoppedAsync(beat);
    }

    [Fact]
    public async Task Stop_CancellationCancelsWaitingAfterKillIsRequested()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);
        Assert.True(
            registry.TryStart(
                ShellHeartbeat.Command,
                out var started,
                out var error),
            error);
        var beat = Path.Combine(root.Path, "beat.txt");
        await ShellHeartbeat.WaitUntilWritingAsync(beat);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => registry.StopAsync(started.TaskId, cancellation.Token));
        await ShellHeartbeat.AssertStoppedAsync(beat);
    }

    [Fact]
    public async Task CompletedTasks_DoNotConsumeActiveTaskSlots()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);

        for (var index = 0; index <= WorkspaceLimits.MaximumBackgroundTasks; index++)
        {
            Assert.True(
                registry.TryStart(
                    "printf done",
                    out var snapshot,
                    out var error),
                error);
            Assert.True(await registry.WaitAnyAsync(
                [snapshot.TaskId],
                includeCompleted: true,
                CancellationToken.None));
            Assert.True(registry.TryGetSnapshot(snapshot.TaskId, out var completed));
            Assert.False(completed.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running);
        }
    }

    [Fact]
    public async Task Logs_RetainNewestOutputWhenTheBufferOverflows()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);
        var command = $"printf '%*s' {WorkspaceLimits.MaximumBackgroundTaskOutputCharacters} ''; printf newest";

        Assert.True(registry.TryStart(command, out var started, out var error), error);
        var snapshot = await WaitForTerminalStatusAsync(registry, started.TaskId);
        var offset = Math.Max(snapshot.LogStartOffset, snapshot.LogEndOffset - 100);

        Assert.True(registry.TryReadLogs(
            snapshot.TaskId,
            offset,
            100,
            out var log));
        Assert.Contains("newest", log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackgroundProcess_ReceivesClosedStandardInput()
    {
        using var root = new TemporaryWorkspace();
        var registry = new BackgroundTaskRegistry(new Workspace(root.Path), timeoutSeconds: null);

        Assert.True(
            registry.TryStart(
                "if read value; then printf unexpected; else printf stdin-closed; fi",
                out var started,
                out var error),
            error);
        var snapshot = await WaitForTerminalStatusAsync(registry, started.TaskId);

        Assert.True(registry.TryReadLogs(
            snapshot.TaskId,
            snapshot.LogStartOffset,
            100,
            out var log));
        Assert.Contains("stdin-closed", log.Text, StringComparison.Ordinal);
    }

    private static async Task<ToolOutput> WaitForStatusAsync(
        BackgroundBashStatusTool status,
        string taskId,
        BackgroundTaskStatus expected)
    {
        var startedAt = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow - startedAt < TimeSpan.FromSeconds(5))
        {
            var output = await status.InvokeAsync(
                JsonToolCall(
                    "2",
                    BackgroundBashStatusTool.ToolName,
                    $$"""{"taskId":"{{taskId}}"}"""));
            if (output.Text.Contains($"status: {expected}", StringComparison.Ordinal))
            {
                return output;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException("The background task did not reach the expected status.");
    }

    private static async Task<BackgroundTaskSnapshot> WaitForTerminalStatusAsync(
        BackgroundTaskRegistry registry,
        string taskId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.True(registry.TryGetSnapshot(taskId, out var snapshot));
        if (snapshot.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running)
        {
            await registry.WaitAnyAsync([taskId], timeout.Token);
            Assert.True(registry.TryGetSnapshot(taskId, out snapshot));
        }

        Assert.Contains(
            snapshot.Status,
            new[]
            {
                BackgroundTaskStatus.Exited,
                BackgroundTaskStatus.Failed,
                BackgroundTaskStatus.TimedOut,
                BackgroundTaskStatus.Stopped
            });
        return snapshot;
    }

    private static string ReadValue(string text, string name)
    {
        var prefix = name + ": ";
        var line = text.Split('\n').Single(item => item.StartsWith(prefix, StringComparison.Ordinal));
        return line[prefix.Length..];
    }
}
