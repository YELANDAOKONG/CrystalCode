namespace CrystalCode.Engine.Home;

/// <summary>Process-local session backend selection.</summary>
public sealed record SessionStorageOptions(
    SessionStorageKind Storage = SessionStorageKind.Sqlite,
    bool SearchAllBackends = false);
