using Crystal.Chat;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the approval reviewer commands need from the session that hosts them.</summary>
internal interface IReviewerHost
{
    HarnessSettings Settings { get; set; }

    HarnessSettings Persisted { get; set; }

    bool TurnActive { get; }

    bool CompactionRunning { get; }

    /// <summary>True while a turn or compaction runs, so a choice waits for the next turn.</summary>
    bool SettingsBusy { get; }

    /// <summary>Writes <see cref="Persisted"/> to <c>config.json</c>.</summary>
    void SavePersisted();

    /// <summary>Applies <paramref name="change"/> to the active and the saved settings, then saves.</summary>
    void SaveSettings(Func<HarnessSettings, HarnessSettings> change);

    void Note(string text);

    void Error(string text);

    /// <summary>Reports that the input chose a setting for the next turn.</summary>
    void Deferred(string note);

    /// <summary>Reports that a command named the active value, so its pending value is dropped.</summary>
    void KeepActive(string note);

    void RebuildExecutors();

    void RefreshSlashCommands();

    void RefreshChrome();

    /// <summary>Builds the client for an enabled reviewer, or reports why it cannot.</summary>
    bool TryPrepareClient(ApprovalModelSettings settings, out IStreamingChatClient? client, out string error);

    /// <summary>Makes <paramref name="client"/> the reviewer's client and releases the previous one.</summary>
    void ReplaceClient(bool extended, ApprovalModelSettings settings, IStreamingChatClient? client);

    /// <summary>Disposes a prepared client that was never installed.</summary>
    void DiscardClient(IStreamingChatClient? client);
}
