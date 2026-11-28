using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Approvals.Interfaces;

namespace CrystalCode.Run;

/// <summary>
/// Declines every call that would have asked the operator. Review and Audit
/// still judge calls before this prompt is reached. Auto-pass and review
/// notifications are recorded by the session and are not denials.
/// </summary>
internal sealed class UnattendedApprovalPrompt : IApprovalPrompt
{
    private int _asked;

    public int Asked => Volatile.Read(ref _asked);

    public ValueTask<ApprovalChoice> AskAsync(
        ToolCall call,
        ToolClassification classification,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _asked);
        return ValueTask.FromResult(ApprovalChoice.Unavailable);
    }

    public void NotifyPassed(
        ToolCall call,
        ToolClassification classification,
        ApprovalPassReason reason,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(reason);
    }

    public void NotifyReviewing(ToolCall call, ApprovalReviewStage stage)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(stage);
    }
}
