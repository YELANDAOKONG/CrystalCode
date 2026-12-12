using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Tests.Sessions;

/// <summary>Records what a settings command asks of its session.</summary>
internal sealed class FakeSettingsHost(HarnessSettings settings)
    : IReviewerHost, ICompactionHost, IResourceModelHost, ITopicHost, IPursueSettingsHost, IPreferencesHost, IOperatorSettingsHost
{
    public HarnessSettings Settings { get; set; } = settings;

    public HarnessSettings Persisted { get; set; } = settings;

    public bool TurnActive { get; set; }

    public bool CompactionRunning { get; set; }

    public bool SettingsBusy { get; set; }

    public string? PrepareError { get; set; }

    public List<string> Notes { get; } = [];

    public List<string> Errors { get; } = [];

    public int Saves { get; private set; }

    public int Rebuilds { get; private set; }

    public int Deferrals { get; private set; }

    public int KeptActive { get; private set; }

    public int Replaced { get; private set; }

    public int OptionPublishes { get; private set; }

    public void SavePersisted() => Saves++;

    public void Persist(HarnessSettings persisted)
    {
        Persisted = persisted;
        Saves++;
    }

    public void SaveSettings(Func<HarnessSettings, HarnessSettings> change)
    {
        Settings = change(Settings);
        Persisted = change(Persisted);
        Saves++;
    }

    public void Note(string text) => Notes.Add(text);

    public void Error(string text) => Errors.Add(text);

    public void Deferred(string note) => Deferrals++;

    public void KeepActive(string note) => KeptActive++;

    public void RebuildExecutors() => Rebuilds++;

    public void RefreshSlashCommands()
    {
    }

    public void RefreshChrome()
    {
    }

    public void PublishOptions() => OptionPublishes++;

    public void PublishPreferences() => PreferencePublishes++;

    public void SetVerbose(VerboseTarget target, bool enabled)
    {
        VerboseChanges.Add((target, enabled));
        Settings = target switch
        {
            VerboseTarget.Tools => Settings.WithVerboseTools(enabled),
            VerboseTarget.Commands => Settings.WithVerboseCommands(enabled),
            VerboseTarget.Results => Settings.WithVerboseResults(enabled),
            VerboseTarget.Calls => Settings.WithVerboseCalls(enabled),
            VerboseTarget.Approvals => Settings.WithVerboseApprovals(enabled),
            VerboseTarget.Review => Settings.WithVerboseReview(enabled),
            _ => Settings.WithVerboseThinking(enabled)
        };
    }

    public void ShowTodoList() => TodoListings++;

    public bool VerboseState(VerboseTarget target) => target switch
    {
        VerboseTarget.Tools => Settings.VerboseTools,
        VerboseTarget.Commands => Settings.VerboseCommands,
        VerboseTarget.Results => Settings.VerboseResults,
        VerboseTarget.Calls => Settings.VerboseCalls,
        VerboseTarget.Approvals => Settings.VerboseApprovals,
        VerboseTarget.Review => Settings.VerboseReview,
        _ => Settings.VerboseThinking
    };

    public IReadOnlyList<PluginStatusFieldRegistration> PluginStatusFields { get; set; } = [];

    public IReadOnlyList<FormatterEntryStatus> FormatterStatus() => [];

    public string? NotificationFailure { get; set; }

    public int NotificationTests { get; private set; }

    public Task<string?> TestNotificationAsync(CancellationToken cancellationToken)
    {
        NotificationTests++;
        return Task.FromResult(NotificationFailure);
    }

    public int PromptReloads { get; private set; }

    public void ReloadPrompts() => PromptReloads++;

    public List<(int Keep, bool IncludeUser)> Trims { get; } = [];

    public int TrimmedResources { get; set; }

    public ResourceTrimResult TrimResources(int keep, bool includeUserResources)
    {
        Trims.Add((keep, includeUserResources));
        return new ResourceTrimResult(TrimmedResources, TrimmedResources * 1024L * 1024L);
    }

    public int PreferencePublishes { get; private set; }

    public List<(VerboseTarget Target, bool Enabled)> VerboseChanges { get; } = [];

    public int TodoListings { get; private set; }

    public bool TryPrepareClient(ApprovalModelSettings settings, bool extended, out IStreamingChatClient? client, out string error)
    {
        client = null;
        error = PrepareError ?? string.Empty;
        return PrepareError is null;
    }

    public void ReplaceClient(bool extended, ApprovalModelSettings settings, IStreamingChatClient? client) =>
        Replaced++;

    public void DiscardClient(IStreamingChatClient? client)
    {
    }

    public bool TryPrepareCompactionClient(
        CompactionModelSettings settings,
        out IStreamingChatClient? client,
        out string error)
    {
        client = null;
        error = PrepareError ?? string.Empty;
        return PrepareError is null;
    }

    public void ReplaceCompactionClient(CompactionModelSettings settings, IStreamingChatClient? client) =>
        Replaced++;

    public void EnsureCompactionClient() => Ensured++;

    public void RefreshCompactor() => CompactorRefreshes++;

    public void ReleaseDescriptionClient(ResourceKind kind) => ReleasedKinds.Add(kind);

    public void StartNaming(bool announce) => NamingStarts.Add(announce);

    public void SaveTopicChange() => TopicSaves++;

    public void Refuse(string command) => Refused.Add(command);

    public void ShowStatus() => StatusShown++;

    public int Ensured { get; private set; }

    public int CompactorRefreshes { get; private set; }

    public List<ResourceKind> ReleasedKinds { get; } = [];

    public List<bool> NamingStarts { get; } = [];

    public int TopicSaves { get; private set; }

    public List<string> Refused { get; } = [];

    public int StatusShown { get; private set; }
}
