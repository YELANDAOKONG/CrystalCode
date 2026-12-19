namespace CrystalCode.Engine.Launch;

/// <summary>
/// Process-only session options a front end received at launch. Values
/// override the saved configuration in memory and are never written to
/// <c>config.json</c>. Text values keep the operator's spelling; parsing and
/// validation happen in <see cref="SessionLaunchOverrides"/>.
/// </summary>
public sealed record SessionLaunchOptions
{
    public string? Provider { get; init; }

    public string? Model { get; init; }

    public string? Home { get; init; }

    public IReadOnlyList<string> AllowRead { get; init; } = [];

    public IReadOnlyList<string> AllowWrite { get; init; } = [];

    public string? Approval { get; init; }

    public string? ApprovalModel { get; init; }

    public string? ApprovalProvider { get; init; }

    public string? ApprovalModelId { get; init; }

    public string? ApprovalThinking { get; init; }

    public string? ApprovalTier { get; init; }

    public string? ApprovalSpeed { get; init; }

    public string? ApprovalContext { get; init; }

    public string? ExtendedApproval { get; init; }

    public string? ExtendedApprovalProvider { get; init; }

    public string? ExtendedApprovalModelId { get; init; }

    public string? ExtendedApprovalThinking { get; init; }

    public string? ExtendedApprovalTier { get; init; }

    public string? ExtendedApprovalSpeed { get; init; }

    public string? ExtendedApprovalContext { get; init; }

    public string? ExtendedApprovalTrigger { get; init; }

    public string? ExtendedApprovalPrimary { get; init; }

    public string? CompactionModel { get; init; }

    public string? CompactionProvider { get; init; }

    public string? CompactionModelId { get; init; }

    public string? CompactionThinking { get; init; }

    public string? CompactionTier { get; init; }

    public string? CompactionSpeed { get; init; }

    public string? CompactionContext { get; init; }

    public string? Topic { get; init; }

    public string? TopicProvider { get; init; }

    public string? TopicModelId { get; init; }

    public string? TopicThinking { get; init; }

    public string? TopicTier { get; init; }

    public string? TopicSpeed { get; init; }

    public string? TopicContext { get; init; }

    public string? PursueProvider { get; init; }

    public string? PursueModelId { get; init; }

    public string? PursueThinking { get; init; }

    public string? PursueTier { get; init; }

    public string? PursueSpeed { get; init; }

    public string? PursueContext { get; init; }

    public string? PursueCompactionProvider { get; init; }

    public string? PursueCompactionModelId { get; init; }

    public string? PursueCompactionThinking { get; init; }

    public string? PursueCompactionTier { get; init; }

    public string? PursueCompactionSpeed { get; init; }

    public string? PursueCompactionContext { get; init; }

    /// <summary>Each entry is <c>name=number</c> or <c>name=unlimited</c>.</summary>
    public IReadOnlyList<string> PursueLimit { get; init; } = [];

    public string? ImageModel { get; init; }

    public string? ImageProvider { get; init; }

    public string? ImageModelId { get; init; }

    public string? ImageThinking { get; init; }

    public string? ImageTier { get; init; }

    public string? ImageSpeed { get; init; }

    public string? ImageContext { get; init; }

    public string? AudioModel { get; init; }

    public string? AudioProvider { get; init; }

    public string? AudioModelId { get; init; }

    public string? AudioThinking { get; init; }

    public string? AudioTier { get; init; }

    public string? AudioSpeed { get; init; }

    public string? AudioContext { get; init; }

    public string? VideoModel { get; init; }

    public string? VideoProvider { get; init; }

    public string? VideoModelId { get; init; }

    public string? VideoThinking { get; init; }

    public string? VideoTier { get; init; }

    public string? VideoSpeed { get; init; }

    public string? VideoContext { get; init; }

    public string? DocumentModel { get; init; }

    public string? DocumentProvider { get; init; }

    public string? DocumentModelId { get; init; }

    public string? DocumentThinking { get; init; }

    public string? DocumentTier { get; init; }

    public string? DocumentSpeed { get; init; }

    public string? DocumentContext { get; init; }

    public bool Plan { get; init; }

    public bool Work { get; init; }

    public string? Mode { get; init; }

    public string? Thinking { get; init; }

    public string? Context { get; init; }

    public string? Tier { get; init; }

    public string? Speed { get; init; }

    public string? TokenEstimator { get; init; }

    public string? TokenEstimatorPlugin { get; init; }

    public string? PromptSet { get; init; }

    public string? PromptAttachments { get; init; }

    public IReadOnlyList<string> PromptAttachment { get; init; } = [];

    public string? Agents { get; init; }

    public int? AgentsConcurrency { get; init; }

    public string? AgentsModelCalls { get; init; }

    public string? AgentsToolCalls { get; init; }

    public string? AgentsDuration { get; init; }

    public string? Skills { get; init; }

    public string? ExternalTools { get; init; }

    public string? Mcp { get; init; }

    public string? Plugins { get; init; }

    public string? Rules { get; init; }

    /// <summary>
    /// Theme name for this process only. Null keeps the saved value.
    /// </summary>
    public string? Theme { get; init; }

    /// <summary>
    /// <c>on</c> or <c>off</c> for the <c>workspaceTrust</c> preference in
    /// this process, including a later move to another directory. Null keeps
    /// the saved value.
    /// </summary>
    public string? WorkspaceTrust { get; init; }

    /// <summary><c>sqlite</c> or <c>json</c> for this process only.</summary>
    public string? SessionStorage { get; init; }

    /// <summary>Whether session reads search both storage backends.</summary>
    public string? SearchAllSessionStorages { get; init; }

    public string? ModelCalls { get; init; }

    public string? ToolCalls { get; init; }

    public string? Duration { get; init; }

    public string? BashTimeout { get; init; }

    public IReadOnlyList<string> DisableTool { get; init; } = [];
}
