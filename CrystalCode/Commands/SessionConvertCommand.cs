using System.Runtime.InteropServices;
using System.Text.Json;

using Spectre.Console;
using Spectre.Console.Cli;

using CrystalCode.Engine.Home;

namespace CrystalCode.Commands;

/// <summary>Copies sessions between saved session stores.</summary>
public sealed class SessionConvertCommand : AsyncCommand<SessionConvertSettings>
{
    private static readonly PosixSignal[] StopSignals = [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    public override async Task<int> ExecuteAsync(
        CommandContext context,
        SessionConvertSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!SessionConvertSettings.TryKind(settings.From, out var from)
            || !SessionConvertSettings.TryKind(settings.To, out var to))
        {
            throw new InvalidOperationException("Session storage backend is invalid.");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var signals = ShutdownSignals.Register(StopSignals, stop.Cancel);
        var json = string.Equals(settings.Format?.Trim(), "json", StringComparison.OrdinalIgnoreCase);
        var rich = settings.Format is null && !Console.IsOutputRedirected;
        var verb = settings.DryRun ? "Checking" : "Converting";
        var options = new SessionConversionOptions(settings.Id, settings.DryRun, settings.Overwrite);

        Task<SessionConversionResult> ConvertAsync(Action<SessionConversionProgress>? progress) =>
            Task.Run(() =>
            {
                try
                {
                    return SessionConverter.Convert(
                        CrystalHome.Resolve(settings.FromHome ?? settings.Home), from,
                        CrystalHome.Resolve(settings.ToHome ?? settings.Home), to,
                        options, progress, stop.Token);
                }
                catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException
                    or InvalidOperationException or UnauthorizedAccessException)
                {
                    return new SessionConversionResult(0, 0, [exception.Message]);
                }
            });

        SessionConversionResult result;
        if (rich)
        {
            result = await AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                [
                    new SpinnerColumn(),
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new ElapsedTimeColumn()
                ])
                .StartAsync(async progressContext =>
                {
                    var task = progressContext.AddTask($"{verb} sessions", maxValue: 1);
                    var summary = await ConvertAsync(progress =>
                    {
                        task.MaxValue = Math.Max(progress.Total, 1);
                        task.Value = progress.Completed;
                        if (progress.CurrentSessionId is { } id)
                        {
                            task.Description = $"{verb} [grey]{Markup.Escape(id)}[/]";
                        }
                    });
                    task.Description = summary.Cancelled ? "Session conversion interrupted" : "Session conversion finished";
                    task.StopTask();
                    return summary;
                });
        }
        else
        {
            result = await ConvertAsync(json ? null : progress =>
            {
                if (progress.CurrentSessionId is { } id)
                {
                    Console.Out.WriteLine($"{verb} session {progress.Completed + 1}/{progress.Total}: {id}");
                }
            });
        }

        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new
            {
                dryRun = settings.DryRun,
                converted = result.Converted,
                wouldConvert = result.WouldConvert,
                skipped = result.Skipped,
                occupied = result.OccupiedIds,
                errors = result.Errors,
                cancelled = result.Cancelled
            }));
        }
        else
        {
            var converted = settings.DryRun ? $"Would convert {result.WouldConvert}" : $"Converted {result.Converted}";
            Console.Out.WriteLine(
                $"{converted}; skipped {result.Skipped}; in use {result.OccupiedIds.Count}; errors {result.Errors.Count}.");
            foreach (var id in result.OccupiedIds)
            {
                Console.Error.WriteLine($"{id}: Session is in use.");
            }

            foreach (var error in result.Errors)
            {
                Console.Error.WriteLine(error);
            }

            if (result.Cancelled)
            {
                Console.Error.WriteLine("Session conversion interrupted.");
            }
        }

        return result.Cancelled ? 130 : result.Errors.Count == 0 && result.OccupiedIds.Count == 0 ? 0 : 1;
    }
}
