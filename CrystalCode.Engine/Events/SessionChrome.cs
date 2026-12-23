using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Events;

/// <summary>
/// Persistent session chrome: provider, model, workspace, mode, approval, thinking,
/// prompt set, selected local context budget in tokens, and the session id.
/// Thinking and prompt set are display labels; an empty prompt set means the default.
/// <see cref="Pending"/> lists values chosen during a turn that apply on the next
/// turn. <see cref="TokenEstimatorNextLaunch"/> is a saved choice that differs
/// from the launch selection. <see cref="Reviewer"/> and
/// <see cref="ExtendedApproval"/> are null while that reviewer is off.
/// <see cref="Compaction"/> is null while the compaction model is off, and
/// <see cref="Image"/>, <see cref="Audio"/>, <see cref="Video"/>, and <see cref="Document"/> while
/// that resource description model is off. <see cref="Topic"/> is the session topic, or empty.
/// </summary>
public sealed record SessionChrome(
    string Model,
    string WorkspaceRoot,
    bool PlanMode,
    ApprovalMode Approval,
    string Thinking,
    string PromptSet,
    int ContextWindow = 0,
    string ServiceTier = "",
    string Speed = "",
    bool AgentsEnabled = false,
    string? Mode = null,
    string Provider = "",
    string SessionId = "",
    SessionPendingSettings? Pending = null,
    ReviewerChrome? Reviewer = null,
    ExtendedApprovalChrome? ExtendedApproval = null,
    SideModelChrome? Compaction = null,
    SideModelChrome? Image = null,
    SideModelChrome? Audio = null,
    SideModelChrome? Video = null,
    string Topic = "",
    SideModelChrome? Document = null)
{
    public SessionMetrics Metrics { get; init; } = new();
    public string? TokenEstimator { get; init; }
    public bool TokenEstimatorFallback { get; init; }
    public string? TokenEstimatorFallbackFrom { get; init; }
    public string? TokenEstimatorNextLaunch { get; init; }
    public int CompactionLimit { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public long? ReportedReasoningTokens { get; init; }
    public int UserTurns { get; init; }
    public int ModelCalls { get; init; }
    public int ToolCalls { get; init; }
    public bool SkillsEnabled { get; init; }
    public bool ExternalToolsEnabled { get; init; }
    public int PlanTools { get; init; }
    public int WorkTools { get; init; }
    public int ExternalTools { get; init; }
    public bool PluginsEnabled { get; init; }
    public int Plugins { get; init; }
    public bool GlobalRulesEnabled { get; init; }
    public bool ProjectRulesEnabled { get; init; }
    public bool McpEnabled { get; init; }
    public int McpServers { get; init; }
    public int McpTools { get; init; }
}
