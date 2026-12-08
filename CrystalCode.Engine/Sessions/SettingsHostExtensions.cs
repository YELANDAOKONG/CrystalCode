using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// The side model selections that report their own failure to the host.
/// </summary>
internal static class SettingsHostExtensions
{
    public static bool TrySelectSlot(
        this ISettingsHost host,
        ApprovalSlotArguments.Request request,
        ModelSettings model,
        string? serviceTier,
        string? speed,
        int? contextWindow,
        string noun,
        out (string? Token, int? Window) selected)
    {
        if (SlotSelection.TryResolve(
                request, model, serviceTier, speed, contextWindow, noun, out selected, out var error))
        {
            return true;
        }

        host.Error(error);
        return false;
    }

    public static bool TrySelectThinking(
        this ISettingsHost host,
        ModelSettings model,
        ThinkingSelection current,
        string? effort,
        string noun,
        out ThinkingSelection selection)
    {
        if (ThinkingSelectionResolver.TryResolve(model, current, effort, noun, out selection, out var error))
        {
            return true;
        }

        host.Error(error);
        return false;
    }
}
