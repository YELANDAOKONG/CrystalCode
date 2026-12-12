namespace CrystalCode.Engine.Home;

/// <summary>Counts and diagnostics from converting saved sessions.</summary>
public sealed record SessionConversionResult(
    int Converted,
    int Skipped,
    IReadOnlyList<string> Errors)
{
    public int WouldConvert { get; init; }

    public IReadOnlyList<string> OccupiedIds { get; init; } = [];

    public bool Cancelled { get; init; }
}
