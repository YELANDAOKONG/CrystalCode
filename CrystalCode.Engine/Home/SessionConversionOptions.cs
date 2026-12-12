namespace CrystalCode.Engine.Home;

/// <summary>Selection and write policy for a session conversion.</summary>
public sealed record SessionConversionOptions(string? SessionId = null, bool DryRun = false, bool Overwrite = false);
