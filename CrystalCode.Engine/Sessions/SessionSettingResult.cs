namespace CrystalCode.Engine.Sessions;

/// <summary>The outcome of a setting operation, independent of chat input.</summary>
public sealed record SessionSettingResult(bool Pending, string? Error, bool InvalidValue = false);
