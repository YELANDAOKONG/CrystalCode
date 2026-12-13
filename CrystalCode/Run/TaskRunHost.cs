using CrystalCode.Commands;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Launch;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Sessions;
using CrystalCode.Launch;
using CrystalCode.Run.Interfaces;

namespace CrystalCode.Run;

/// <summary>Runs one process-local task and owns its lifetime and process result.</summary>
internal static class TaskRunHost
{
    public static async Task<int> ExecuteAsync(
        TaskRunSettings settings,
        TextReader input,
        TextWriter output,
        TextWriter error,
        bool inputRedirected,
        PluginRegistry? plugins,
        CancellationToken cancellationToken,
        bool colorOutput = false,
        int? outputWidth = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (!RunFormat.TryParse(settings.Format, out var format, out var formatError))
        {
            await error.WriteLineAsync(formatError);
            return RunExit.Invalid;
        }

        bool? cards = settings.Cards?.Trim().ToLowerInvariant() switch
        {
            null or "on" => true,
            "off" => false,
            _ => null
        };
        if (cards is not { } showCards)
        {
            await error.WriteLineAsync("--cards must be on or off.");
            return RunExit.Invalid;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stdout = new RunOutput(output, stop);
        IRunLog log = format switch
        {
            RunFormat.Json => new RunJsonLog(stdout, settings.ShowThinking),
            _ => new RunLog(
                stdout,
                settings.ShowThinking,
                richFormatting: format == RunFormat.Rich,
                colorOutput: colorOutput,
                outputWidth: outputWidth,
                showCards: showCards)
        };
        var observer = new RunObserver(log);
        var approvals = new UnattendedApprovalPrompt();
        var questions = new UnattendedUserPrompt();
        CodingSession? session = null;
        var phase = "input";
        if (log is RunJsonLog json)
        {
            json.Start();
        }

        RunResult result;
        try
        {
            result = await RunAsync(stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            result = new RunResult(RunExit.Interrupted, "interrupted", session is null ? null : "interrupted",
                observer.StopReason);
        }
        catch (Exception)
        {
            await error.WriteLineAsync(phase switch
            {
                "input" => "Could not read the task.",
                "launch" => "Could not start the session.",
                _ => "Could not finish the turn."
            });
            result = phase == "turn"
                ? new RunResult(RunExit.Failed, "turn_failed", "failed", observer.StopReason)
                : new RunResult(RunExit.Invalid, phase + "_failed");
        }

        if (session is not null)
        {
            try
            {
                if (session.TurnTask is { } turn)
                {
                    session.TryInterrupt();
                    await turn.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await session.FinishTurnAsync(CancellationToken.None);
                }
            }
            catch (Exception)
            {
                result = ReportCloseFailure(result, "turn_collection_failed");
                await error.WriteLineAsync("Could not collect the last turn.");
            }

            try
            {
                result = result with { Closure = await session.CloseAsync() };
            }
            catch (Exception)
            {
                result = ReportCloseFailure(result, "session_close_failed");
                await error.WriteLineAsync("Could not close and save the session.");
            }
        }

        result = result with { TurnReason = observer.StopReason };
        log.Finish(result);
        if (stdout.Failed)
        {
            await error.WriteLineAsync("Could not write run output to stdout.");
            return RunExit.Failed;
        }

        return result.Code;

        async Task<RunResult> RunAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var task = await ReadTaskAsync(settings, input, inputRedirected, token);
            if (task is null)
            {
                await error.WriteLineAsync("Pass a task, or pipe the task on stdin.");
                return new RunResult(RunExit.Invalid, "missing_task");
            }

            if (SessionCommand.TryParse(task, out _))
            {
                await error.WriteLineAsync("crystal run accepts one task, not a slash command.");
                return new RunResult(RunExit.Invalid, "slash_command");
            }

            phase = "launch";
            if (!SessionLaunchOverrides.TryReadWorkspaceTrust(
                    settings.WorkspaceTrust, out var checkWorkspaceTrust, out var trustError))
            {
                await error.WriteLineAsync(trustError);
                return new RunResult(RunExit.Invalid, "invalid_workspace_trust");
            }

            var prepared = await SessionLauncher.PrepareAsync(
                HostLaunch.WithBuiltInSearch(new SessionLaunchRequest(
                    settings.ToOptions(),
                    Environment.CurrentDirectory,
                    settings.Workspace,
                    settings.Space,
                    Trust: checkWorkspaceTrust ? SessionTrustCheck.Require : SessionTrustCheck.Skip,
                    PersistSelection: false) { Source = SessionSource.Run }),
                trust: null,
                chooser: null,
                token);
            if (prepared.Launch is not { } launch)
            {
                await error.WriteLineAsync(prepared.Error);
                return prepared.Failure == SessionLaunchFailureKind.Untrusted
                    ? new RunResult(RunExit.Denied, "workspace_untrusted")
                    : new RunResult(RunExit.Invalid, "launch_failed");
            }

            foreach (var note in launch.Notes)
            {
                await error.WriteLineAsync(note);
            }

            launch = launch with { Settings = launch.Settings.WithOperatorNotify(OperatorNotifySettings.Off) };
            session = launch.CreateSession(
                new SessionFrontEnd(
                    observer,
                    approvals,
                    questions,
                    new UnattendedSessionChooser(),
                    new UnattendedTrustPrompt()),
                plugins ?? PluginRegistry.CreateBuiltIn());
            log.BindSession(session.SessionId);
            await session.StartAsync(token);
            if (launch.Mode is not null && !session.TrySetMode(launch.Mode, out var modeError))
            {
                await error.WriteLineAsync(modeError);
                return new RunResult(RunExit.Invalid, "invalid_mode");
            }

            phase = "turn";
            var runner = new SessionRunner(session);
            var submitted = runner.SubmitAsync(settings.Pursue ? "/pursue start " + task : task);
            runner.Complete();
            var quit = await runner.RunAsync(token);
            var accepted = await submitted;
            if (quit)
            {
                return new RunResult(RunExit.Interrupted, "quit", "quit");
            }

            if (observer.StopReason is not { } reason)
            {
                token.ThrowIfCancellationRequested();
                if (!accepted.TurnActive)
                {
                    await error.WriteLineAsync("The task did not start a turn.");
                    return new RunResult(RunExit.Invalid, "turn_not_started");
                }

                return new RunResult(RunExit.Failed, "turn_failed", "failed");
            }

            var operatorDenied = approvals.Asked > 0 || questions.Dismissed > 0;
            var (code, status) = RunExit.From(reason, operatorDenied);
            return new RunResult(code, code == RunExit.Denied ? "operator_unavailable" : reason.Value, status);
        }
    }

    private static RunResult ReportCloseFailure(RunResult result, string reason) =>
        result with
        {
            CloseFailure = result.CloseFailure ?? reason,
            Code = result.Code is RunExit.Completed or RunExit.Denied ? RunExit.Failed : result.Code,
            Reason = result.Code is RunExit.Completed or RunExit.Denied ? reason : result.Reason,
            PlainStatus = result.Code is RunExit.Completed or RunExit.Denied ? "failed" : result.PlainStatus
        };

    private static async Task<string?> ReadTaskAsync(
        TaskRunSettings settings,
        TextReader input,
        bool inputRedirected,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(settings.TaskText))
        {
            return settings.TaskText.Trim();
        }

        if (!inputRedirected)
        {
            return null;
        }

        // Some console readers cannot interrupt an in-flight native read. Let the
        // command complete on cancellation even when the pipe's writer stays open.
        var read = Task.Run(() => input.ReadToEndAsync(cancellationToken), CancellationToken.None);
        var text = await read.WaitAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }
}
