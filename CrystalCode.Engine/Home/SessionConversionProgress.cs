namespace CrystalCode.Engine.Home;

/// <summary>Progress for converting one saved session to another backend.</summary>
public sealed record SessionConversionProgress(
    int Completed,
    int Total,
    string? CurrentSessionId,
    int Converted,
    int Skipped);
