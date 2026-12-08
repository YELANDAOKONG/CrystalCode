using CrystalCode.Engine.Formatting;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the operator settings commands need from the session that hosts them.</summary>
internal interface IOperatorSettingsHost : ISettingsHost
{
    /// <summary>How each configured formatter entry stands now.</summary>
    IReadOnlyList<FormatterEntryStatus> FormatterStatus();

    /// <summary>Runs the configured operator notification once. Returns null on success, or the failure.</summary>
    Task<string?> TestNotificationAsync(CancellationToken cancellationToken);

    /// <summary>Re-resolves the prompts after the rule files setting changed.</summary>
    void ReloadPrompts();

    /// <summary>Leaves resources older than the newest <paramref name="keep"/> out of model requests.</summary>
    ResourceTrimResult TrimResources(int keep, bool includeUserResources);
}
