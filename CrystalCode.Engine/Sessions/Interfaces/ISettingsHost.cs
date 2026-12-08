using Crystal.Chat;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What a settings command needs from the session that hosts it.</summary>
internal interface ISettingsHost
{
    HarnessSettings Settings { get; set; }

    HarnessSettings Persisted { get; set; }

    bool TurnActive { get; }

    bool CompactionRunning { get; }

    /// <summary>True while a turn or compaction runs, so a choice waits for the next turn.</summary>
    bool SettingsBusy { get; }

    /// <summary>Writes <see cref="Persisted"/> to <c>config.json</c>.</summary>
    void SavePersisted();

    /// <summary>Writes <paramref name="persisted"/> to <c>config.json</c>, then keeps it as <see cref="Persisted"/>.</summary>
    void Persist(HarnessSettings persisted);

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

    void PublishOptions();

    /// <summary>Publishes the display preferences to every front end.</summary>
    void PublishPreferences();

    /// <summary>Disposes a prepared client that was never installed.</summary>
    void DiscardClient(IStreamingChatClient? client);
}
