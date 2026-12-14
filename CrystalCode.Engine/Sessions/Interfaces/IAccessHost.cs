using CrystalCode.Engine.Home;
using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the <c>/access</c> command needs from the session that hosts it.</summary>
internal interface IAccessHost
{
    Workspace Workspace { get; }

    /// <summary>True while a turn runs or a compaction is in flight.</summary>
    bool TurnOrCompactionRunning { get; }

    CrystalHome Home { get; }

    void Note(string text);

    void ReportAccess(AccessListing listing);

    void Error(string text);

    /// <summary>Adds or replaces a session directory rule.</summary>
    bool TrySetDirectoryAccess(string path, string mode, out string error);

    /// <summary>Validates a rule without adding it.</summary>
    bool TryResolveDirectoryAccess(string path, string mode, out DirectoryAccess rule, out string error);

    /// <summary>Rebuilds the system prompt and saves the session after a rule was removed.</summary>
    void AccessRemoved();
}
