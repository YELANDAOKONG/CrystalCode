using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Reviewer settings chosen during a turn that apply when it ends.
/// </summary>
internal sealed record ReviewerPending(
    ThinkingSelection? ApprovalThinking,
    ThinkingSelection? ExtendedThinking,
    ReviewRiskLevel? ExtendedTrigger,
    bool? ExtendedPrimary);
