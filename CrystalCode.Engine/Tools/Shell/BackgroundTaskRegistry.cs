using System.Text.Json;

using Crystal.Tools;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Tools.Shell;

/// <summary>
/// Owns background Bash tasks for one live session. Tasks are not persisted.
/// </summary>
public sealed class BackgroundTaskRegistry : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, BackgroundBashTask> _tasks = new(StringComparer.Ordinal);
    private readonly Workspace _workspace;
    private readonly int? _timeoutSeconds;
    private bool _disposed;
    private readonly List<ForegroundOutput> _foreground = [];

    private readonly BashEventPump? _pump;

    internal BackgroundTaskRegistry(Workspace workspace, int? timeoutSeconds, Action<SessionEvent> publish)
        : this(workspace, timeoutSeconds)
    {
        _pump = new BashEventPump(publish);
    }

    internal Task FinishReportingAsync() => _pump?.CompleteAsync() ?? Task.CompletedTask;

    internal ForegroundOutput Track(string callId)
    {
        var output = new ForegroundOutput(callId, Remove, _pump);
        lock (_gate)
        {
            _foreground.Add(output);
            output.Signal();
        }
        return output;

        void Remove(ForegroundOutput item)
        {
            lock (_gate)
            {
                _foreground.Remove(item);
            }
        }
    }

    internal IReadOnlyList<BashPreview> Previews(bool includeBackground = true)
    {
        lock (_gate)
        {
            if (!includeBackground)
            {
                return [.. _foreground.Select(item => item.Snapshot())];
            }
            return [.. _foreground.Select(item => item.Snapshot()),
                .. _tasks.Values.Where(task => task.IsActive).Select(task => task.Preview())];
        }
    }

    public BackgroundTaskRegistry(
        Workspace workspace,
        int? timeoutSeconds = WorkspaceLimits.BackgroundBashTimeoutSeconds)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (!BashTool.IsSupported(timeoutSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeoutSeconds),
                timeoutSeconds,
                "Background bash timeout must be a positive supported number of seconds, or unlimited.");
        }

        _workspace = workspace;
        _timeoutSeconds = timeoutSeconds;
    }

    public bool TryStart(
        string command,
        out BackgroundTaskSnapshot snapshot,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(command);
        snapshot = null!;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(command))
        {
            error = "Arguments must include a command string.";
            return false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                error = "The session is closed.";
                return false;
            }

            var activeCount = _tasks.Values.Count(static task => task.IsActive);
            if (activeCount >= WorkspaceLimits.MaximumBackgroundTasks)
            {
                error = $"The session already has {WorkspaceLimits.MaximumBackgroundTasks} active background tasks.";
                return false;
            }

            var taskId = "task_" + Guid.NewGuid().ToString("N")[..12];
            var task = new BackgroundBashTask(taskId, command, _workspace.Root, _timeoutSeconds);
            if (!task.Start())
            {
                error = task.StartError;
                return false;
            }

            _tasks.Add(taskId, task);
            task.ReportTo(_pump);
            snapshot = task.Snapshot();
            return true;
        }
    }

    /// <summary>Every task this session started, newest first.</summary>
    public IReadOnlyList<BackgroundTaskSnapshot> List()
    {
        lock (_gate)
        {
            return [.. _tasks.Values
                .Select(static task => task.Snapshot())
                .OrderByDescending(static snapshot => snapshot.StartedUtc)
                .ThenBy(static snapshot => snapshot.TaskId, StringComparer.Ordinal)];
        }
    }

    public bool TryGetSnapshot(string taskId, out BackgroundTaskSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(taskId);
        lock (_gate)
        {
            if (_tasks.TryGetValue(taskId, out var task))
            {
                snapshot = task.Snapshot();
                return true;
            }
        }

        snapshot = null!;
        return false;
    }

    public bool TryReadLogs(
        string taskId,
        int offset,
        int limit,
        out BackgroundTaskLog log)
    {
        ArgumentNullException.ThrowIfNull(taskId);
        if (offset < 0)
        {
            log = new BackgroundTaskLog("The log offset must not be negative.", offset, false, false);
            return false;
        }

        if (limit <= 0 || limit > WorkspaceLimits.MaximumBackgroundLogCharacters)
        {
            log = new BackgroundTaskLog(
                $"The log limit must be between 1 and {WorkspaceLimits.MaximumBackgroundLogCharacters}.",
                offset,
                false,
                false);
            return false;
        }

        lock (_gate)
        {
            if (_tasks.TryGetValue(taskId, out var task))
            {
                log = task.ReadLogs(offset, limit);
                return !log.OffsetExpired;
            }
        }

        log = new BackgroundTaskLog("The background task was not found in this session.", offset, false, false);
        return false;
    }

    /// <summary>
    /// Waits until any listed task of this session ends. Returns false at once
    /// when none of them is still running, including ids that are unknown.
    /// </summary>
    public Task<bool> WaitAnyAsync(IReadOnlyList<string> taskIds, CancellationToken cancellationToken) =>
        WaitAnyAsync(taskIds, includeCompleted: false, cancellationToken);

    internal async Task<bool> WaitAnyAsync(
        IReadOnlyList<string> taskIds,
        bool includeCompleted,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        var waits = new List<Task>();
        lock (_gate)
        {
            foreach (var id in taskIds)
            {
                if (!_tasks.TryGetValue(id, out var task))
                {
                    continue;
                }

                if (task.IsActive)
                {
                    waits.Add(task.Completion);
                }
                else if (includeCompleted)
                {
                    return true;
                }
            }
        }

        if (waits.Count == 0)
        {
            return false;
        }

        await Task.WhenAny(waits).WaitAsync(cancellationToken);
        return true;
    }

    internal async Task<bool> StopConfirmedAsync(string taskId, CancellationToken cancellationToken)
    {
        var call = new ToolCall(Guid.NewGuid().ToString("N"), BackgroundBashStopTool.ToolName,
            JsonSerializer.Serialize(new { taskId }), ToolInputKind.Json);
        // The operator confirmed this exact call. Never dispatch a replacement or a different task.
        var executor = new ToolExecutor(new ToolCatalog([new BackgroundBashStopTool(this)]),
            new ToolExecutionOptions(ToolExecutionMode.Serial, 1),
            (candidate, _) => ValueTask.FromResult(candidate == call && TryGetSnapshot(taskId, out var task)
                && task.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running
                ? ToolInvocationDecision.Execute
                : ToolInvocationDecision.Reject(new ToolOutput("Task is no longer active.", ToolResultStatus.Failure))));
        var results = await executor.ExecuteAsync([call], cancellationToken);
        return results[0].Status == ToolResultStatus.Success;
    }

    public async Task<BackgroundTaskSnapshot?> StopAsync(
        string taskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taskId);
        BackgroundBashTask? task;
        lock (_gate)
        {
            _tasks.TryGetValue(taskId, out task);
        }

        if (task is null)
        {
            return null;
        }

        await task.StopAsync(cancellationToken);
        return task.Snapshot();
    }

    public async Task StopAllAsync()
    {
        BackgroundBashTask[] tasks;
        lock (_gate)
        {
            tasks = [.. _tasks.Values];
        }

        foreach (var task in tasks)
        {
            await task.StopAsync();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ = FinishReportingAsync();
            foreach (var task in _tasks.Values)
            {
                task.Stop();
            }
        }
    }
}
