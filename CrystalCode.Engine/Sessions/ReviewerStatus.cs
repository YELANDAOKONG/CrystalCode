using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// How an approval reviewer shows in <c>/status</c> and the status line.
/// </summary>
internal static class ReviewerStatus
{
    public static string Thinking(HarnessSettings settings, ApprovalModelSettings reviewer)
    {
        var model = settings.Catalog.GetModel(
            new ProviderName(reviewer.Provider!),
            reviewer.Model!);
        return ThinkingStatus.For(model, reviewer.ThinkingEffort);
    }

    /// <summary>
    /// Provider and model, plus the effective tier and speed when either is set.
    /// </summary>
    public static string Model(HarnessSettings settings, ApprovalModelSettings reviewer)
    {
        var text = reviewer.Provider + " / " + reviewer.Model;
        var selected = settings.ForReviewer(reviewer);
        foreach (var slot in new[]
                 {
                     CatalogSlotStatus.For("Tier", selected.ServiceTier),
                     CatalogSlotStatus.For("Speed", selected.Speed),
                     ContextStatus.For(reviewer.ContextWindow)
                 })
        {
            if (slot.Length > 0)
            {
                text += "  ·  " + slot;
            }
        }

        return text;
    }

    public static ReviewerChrome? Chrome(HarnessSettings settings, ApprovalModelSettings reviewer) =>
        reviewer.Enabled
            ? new ReviewerChrome(
                reviewer.Provider!,
                reviewer.Model!,
                ThinkingStatus.For(
                    settings.Catalog.GetModel(new ProviderName(reviewer.Provider!), reviewer.Model!),
                    reviewer.ThinkingEffort) is { Length: > 0 } thinking && thinking != "Think Default"
                    ? thinking
                    : string.Empty,
                CatalogSlotStatus.For("Tier", reviewer.ServiceTier),
                CatalogSlotStatus.For("Speed", reviewer.Speed),
                ContextStatus.For(reviewer.ContextWindow))
            : null;
}
