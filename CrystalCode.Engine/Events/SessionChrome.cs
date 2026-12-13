using CrystalCode.Engine.Approvals;

namespace CrystalCode.Engine.Events;

/// <summary>
/// Persistent session chrome: provider, model, workspace, mode, approval, thinking,
/// prompt set, selected local context budget in tokens, and the session id, plus the
/// enabled entry counts for plugins, skills, external tools, and provider-native tools.
/// <see cref="Extensions"/> is null while those counts are not loaded yet.
/// Thinking and prompt set are display labels; an empty prompt set means the default.
/// Every field is the active value. <see cref="Pending"/> lists values chosen
/// during a turn that apply on the next turn. <see cref="Reviewer"/> and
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
    SideModelChrome? Document = null,
    ExtensionsChrome? Extensions = null);
