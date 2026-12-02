using Spectre.Console;
using Spectre.Console.Cli;

namespace CrystalCode.Commands;

/// <summary>Options for copying sessions between their supported storage backends.</summary>
public sealed class SessionConvertSettings : CommandSettings
{
    [CommandOption("--home <PATH>")]
    public string? Home { get; init; }

    [CommandOption("--from <sqlite|json>")]
    public string? From { get; init; }

    [CommandOption("--to <sqlite|json>")]
    public string? To { get; init; }

    [CommandOption("--overwrite")]
    public bool Overwrite { get; init; }

    [CommandOption("--format <text>")]
    public string? Format { get; init; }

    public override ValidationResult Validate()
    {
        if (!TryKind(From, out _))
        {
            return ValidationResult.Error("--from must be sqlite or json.");
        }

        if (!TryKind(To, out _))
        {
            return ValidationResult.Error("--to must be sqlite or json.");
        }

        if (!string.IsNullOrWhiteSpace(Format)
            && !Format.Trim().Equals("text", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Error("--format must be text.");
        }

        return string.Equals(From, To, StringComparison.OrdinalIgnoreCase)
            ? ValidationResult.Error("--from and --to must differ.")
            : ValidationResult.Success();
    }

    public static bool TryKind(string? value, out CrystalCode.Engine.Home.SessionStorageKind kind)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "sqlite":
                kind = CrystalCode.Engine.Home.SessionStorageKind.Sqlite;
                return true;
            case "json":
                kind = CrystalCode.Engine.Home.SessionStorageKind.Json;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
