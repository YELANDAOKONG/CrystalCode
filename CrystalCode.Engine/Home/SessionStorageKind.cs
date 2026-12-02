namespace CrystalCode.Engine.Home;

/// <summary>The persisted backend used for session reads and writes.</summary>
public enum SessionStorageKind
{
    /// <summary>The default relational session database.</summary>
    Sqlite,

    /// <summary>One JSON file per session, convenient for external tooling.</summary>
    Json
}
