using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Approvals.Interfaces;

namespace CrystalCode.Terminal.Approvals;

/// <summary>
/// Permission overlay. Notification rendering belongs to the source-scoped session projection.
/// Keys share the session frame loop; not a Live widget.
/// </summary>
public sealed class ApprovalPrompt : IApprovalPrompt
{
    private readonly SessionRenderer _renderer;

    public ApprovalPrompt(SessionRenderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        _renderer = renderer;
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

    public async ValueTask<ApprovalChoice> AskAsync(
        ToolCall call,
        ToolClassification classification,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        _renderer.PauseComposer();
        try
        {
            var card = ApprovalCard.AskWidget(call, classification, review, extendedReview);
            _renderer.SetOverlay(card);
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = await _renderer.ReadKeyAsync(cancellationToken);
                if (key is { Key: ConsoleKey.R, Modifiers: 0 or ConsoleModifiers.Shift })
                {
                    var reason = await _renderer.ReadOverlayInputAsync(
                        string.Empty,
                        (text, cursor) => ApprovalCard.DenialReasonWidget(call, text, cursor),
                        cancellationToken);
                    if (reason is not null)
                    {
                        return ApprovalChoice.DenyWithReason(reason);
                    }

                    _renderer.SetOverlay(card);
                    continue;
                }

                if (ApprovalKeys.TryMap(key.Key, out var choice, classification.AllowsReusableGrant))
                {
                    return choice;
                }
            }
        }
        finally
        {
            _renderer.ClearOverlay();
            _renderer.ResumeComposer();
        }
    }
}
