using CrystalCode.Engine.Home;

using Spectre.Console.Cli;

namespace CrystalCode.Commands;

/// <summary>Copies sessions from one storage backend into the other.</summary>
public sealed class SessionConvertCommand : AsyncCommand<SessionConvertSettings>
{
    public override Task<int> ExecuteAsync(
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

        var result = SessionConverter.Convert(CrystalHome.Resolve(settings.Home), from, to, settings.Overwrite);
        Console.Out.WriteLine($"Converted {result.Converted}; skipped {result.Skipped}.");
        foreach (var error in result.Errors)
        {
            Console.Error.WriteLine(error);
        }

        return Task.FromResult(result.Errors.Count == 0 ? 0 : 1);
    }
}
