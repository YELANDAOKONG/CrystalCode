namespace CrystalCode.Engine.Sessions.Exports;

internal sealed record SessionExportTarget(
    string Format,
    bool IncludeSystem,
    string FileName,
    string MediaType,
    string? OutputPath = null);
