using Crystal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// How the compaction and resource description models show in <c>/status</c>
/// and the status line.
/// </summary>
internal static class SideModelStatus
{
    public static string? CompactionText(HarnessSettings settings)
    {
        var compaction = settings.CompactionModel;
        if (!compaction.Enabled || !compaction.HasSelection)
        {
            return null;
        }

        var text = compaction.Provider + " / " + compaction.Model;
        try
        {
            var model = settings.Catalog.GetModel(
                new ProviderName(compaction.Provider!),
                compaction.Model!);
            var thinking = ThinkingStatus.For(model, compaction.ThinkingEffort);
            if (thinking.Length > 0 && thinking != "Think Default")
            {
                text += "  ·  " + thinking;
            }

            var selected = settings.ForCompaction(compaction);
            foreach (var slot in new[]
                     {
                         CatalogSlotStatus.For("Tier", selected.ServiceTier),
                         CatalogSlotStatus.For("Speed", selected.Speed),
                         ContextStatus.For(compaction.ContextWindow)
                     })
            {
                if (slot.Length > 0)
                {
                    text += "  ·  " + slot;
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return text;
        }

        return text;
    }

    public static SideModelChrome? CompactionChrome(CompactionModelSettings compaction) =>
        compaction.Enabled
            ? Chrome(
                compaction.Provider!,
                compaction.Model!,
                compaction.ThinkingEffort,
                compaction.ServiceTier,
                compaction.Speed,
                compaction.ContextWindow)
            : null;

    public static SideModelChrome? ResourceChrome(ResourceModelSettings resource) =>
        resource.Enabled
            ? Chrome(
                resource.Provider!,
                resource.Model!,
                resource.ThinkingEffort,
                resource.ServiceTier,
                resource.Speed,
                resource.ContextWindow)
            : null;

    private static SideModelChrome Chrome(
        string provider,
        string model,
        ThinkingSelection thinking,
        string? serviceTier,
        string? speed,
        int? contextWindow) =>
        new(
            provider,
            model,
            thinking == ThinkingSelection.Default ? string.Empty : "Think " + ThinkingLabel.For(thinking),
            CatalogSlotStatus.For("Tier", serviceTier),
            CatalogSlotStatus.For("Speed", speed),
            ContextStatus.For(contextWindow));
}
