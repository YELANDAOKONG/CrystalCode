using CrystalCode.Engine.Home;

using Spectre.Console;
using Spectre.Console.Cli;

namespace CrystalCode.Commands;

/// <summary>Copies sessions from one storage backend into the other.</summary>
public sealed class SessionConvertCommand : AsyncCommand<SessionConvertSettings>
{
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        SessionConvertSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        if (!SessionConvertSettings.TryKind(settings.From, out var from)
            || !SessionConvertSettings.TryKind(settings.To, out var to))
        {
            throw new InvalidOperationException("Session storage backend is invalid.");
        }

        var home = CrystalHome.Resolve(settings.Home);
        var plain = !string.IsNullOrWhiteSpace(settings.Format);
        SessionConversionResult? result = null;
        if (plain)
        {
            result = await Task.Run(
                () => SessionConverter.Convert(
                    home,
                    from,
                    to,
                    settings.Overwrite,
                    progress =>
                    {
                        if (progress.CurrentSessionId is { } id)
                        {
                            Console.Out.WriteLine(
                                $"Converting session {progress.Completed + 1}/{progress.Total}: {id}");
                        }
                    },
                    cancellationToken),
                cancellationToken);
        }
        else
        {
            await AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                [
                    new SpinnerColumn(),
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new ElapsedTimeColumn()
                ])
                .StartAsync(async context =>
                {
                    var task = context.AddTask("Converting sessions", maxValue: 1);
                    result = await Task.Run(
                        () => SessionConverter.Convert(
                            home,
                            from,
                            to,
                            settings.Overwrite,
                            progress =>
                            {
                                task.MaxValue = Math.Max(progress.Total, 1);
                                task.Value = progress.Completed;
                                if (progress.CurrentSessionId is { } id)
                                {
                                    task.Description = $"Converting [grey]{Markup.Escape(id)}[/]";
                                }
                                else if (progress.Total == 0)
                                {
                                    task.Description = "No sessions to convert";
                                }
                            },
                            cancellationToken),
                        cancellationToken);
                    task.Value = task.MaxValue;
                    task.Description = "Session conversion complete";
                });
        }

        var convertedResult = result
            ?? throw new InvalidOperationException("Session conversion did not produce a result.");
        if (plain)
        {
            Console.Out.WriteLine($"Converted {convertedResult.Converted}; skipped {convertedResult.Skipped}.");
        }
        else
        {
            AnsiConsole.MarkupLine(
                $"[green]Converted {convertedResult.Converted}[/]; [yellow]skipped {convertedResult.Skipped}[/].");
        }

        foreach (var error in convertedResult.Errors)
        {
            Console.Error.WriteLine(error);
        }

        return convertedResult.Errors.Count == 0 ? 0 : 1;
    }
}
