using Crystal.Chat;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the compaction commands need from the session that hosts them.</summary>
internal interface ICompactionHost : ISettingsHost
{
    /// <summary>Builds the client for an enabled compaction model, or reports why it cannot.</summary>
    bool TryPrepareCompactionClient(CompactionModelSettings settings, out IStreamingChatClient? client, out string error);

    /// <summary>Makes <paramref name="client"/> the compaction client and releases the previous one.</summary>
    void ReplaceCompactionClient(CompactionModelSettings settings, IStreamingChatClient? client);

    /// <summary>Builds the compaction client the current settings call for, if it is missing.</summary>
    void EnsureCompactionClient();

    /// <summary>Rebuilds the compactor so it follows the current compaction thinking gear.</summary>
    void RefreshCompactor();
}
