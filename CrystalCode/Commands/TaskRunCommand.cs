using System.Runtime.InteropServices;

using Spectre.Console;
using Spectre.Console.Cli;

using CrystalCode.Run;

namespace CrystalCode.Commands;

/// <summary>Runs one task without a terminal, then exits.</summary>
public sealed class TaskRunCommand : AsyncCommand<TaskRunSettings>
{
    private static readonly PosixSignal[] StopSignals = [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    public override async Task<int> ExecuteAsync(
        CommandContext context,
        TaskRunSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var signals = ShutdownSignals.Register(StopSignals, stop.Cancel);
        var output = Console.Out;
        var error = Console.Error;
        var console = AnsiConsole.Console;
        var formatParsed = RunFormat.TryParse(settings.Format, out var format, out _);
        var json = formatParsed && format == RunFormat.Json;
        var richTerminal = formatParsed
            && format == RunFormat.Rich
            && !Console.IsOutputRedirected;
        var colorOutput = richTerminal && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        if (json)
        {
            Console.SetOut(error);
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(error)
            });
        }

        try
        {
            return await TaskRunHost.ExecuteAsync(
                settings,
                Console.In,
                output,
                error,
                Console.IsInputRedirected,
                plugins: null,
                stop.Token,
                colorOutput: colorOutput,
                outputWidth: richTerminal ? console.Profile.Width : null);
        }
        finally
        {
            if (json)
            {
                Console.SetOut(output);
                AnsiConsole.Console = console;
            }
        }
    }
}
