using System.ComponentModel;

using Spectre.Console;
using Spectre.Console.Cli;

using CrystalCode.Engine.Home;

namespace CrystalCode.Commands;

/// <summary>Options for copying sessions between their supported storage backends.</summary>
public sealed class SessionConvertSettings : CommandSettings
{
    [CommandOption("--home <PATH>")]
    [Description("Default Crystal Home for both stores.")]
    public string? Home { get; init; }

    [CommandOption("--from-home <PATH>")]
    [Description("Crystal Home containing the source store.")]
    public string? FromHome { get; init; }

    [CommandOption("--to-home <PATH>")]
    [Description("Crystal Home for the destination store.")]
    public string? ToHome { get; init; }

    [CommandOption("--from <sqlite|json>")]
    [Description("Source storage backend.")]
    public string? From { get; init; }

    [CommandOption("--to <sqlite|json>")]
    [Description("Destination storage backend.")]
    public string? To { get; init; }

    [CommandOption("--overwrite")]
    [Description("Replace destination sessions with matching ids.")]
    public bool Overwrite { get; init; }

    [CommandOption("--id <ID>")]
    [Description("Copy only the specified saved session.")]
    public string? Id { get; init; }

    [CommandOption("--dry-run")]
    [Description("Check what would be copied without saving sessions.")]
    public bool DryRun { get; init; }

    [CommandOption("--format <text|json>")]
    [Description("Select plain text or a JSON summary.")]
    public string? Format { get; init; }

    public override ValidationResult Validate()
    {
        if (!TryKind(From, out var from))
        {
            return ValidationResult.Error("--from must be sqlite or json.");
        }

        if (!TryKind(To, out var to))
        {
            return ValidationResult.Error("--to must be sqlite or json.");
        }

        if (Format is not null && Format.Trim().ToLowerInvariant() is not ("text" or "json"))
        {
            return ValidationResult.Error("--format must be text or json.");
        }

        if (Id is not null && !SessionConverter.IsConversionId(Id))
        {
            return ValidationResult.Error("--id must be a valid session id.");
        }

        if (Home is not null && string.IsNullOrWhiteSpace(Home)
            || FromHome is not null && string.IsNullOrWhiteSpace(FromHome)
            || ToHome is not null && string.IsNullOrWhiteSpace(ToHome))
        {
            return ValidationResult.Error("Home paths must contain a directory path.");
        }

        return from == to && FromHome is null && ToHome is null
            ? ValidationResult.Error("--from and --to must differ.")
            : ValidationResult.Success();
    }

    public static bool TryKind(string? value, out SessionStorageKind kind)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "sqlite":
                kind = SessionStorageKind.Sqlite;
                return true;
            case "json":
                kind = SessionStorageKind.Json;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
