namespace CrystalCode.Engine.Home;

/// <summary>Counts and diagnostics from converting sessions between backends.</summary>
public sealed record SessionConversionResult(
    int Converted,
    int Skipped,
    IReadOnlyList<string> Errors);
