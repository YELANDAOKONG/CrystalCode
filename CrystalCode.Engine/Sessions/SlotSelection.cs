using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;

using Crystal;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Resolves a side model's tier, speed, or context command for the approval,
/// compaction, resource, topic, and pursue models.
/// </summary>
internal static class SlotSelection
{
    public static string Label(SideModelSlot slot) => slot switch
    {
        SideModelSlot.ServiceTier => "Service tier",
        SideModelSlot.Speed => "Speed",
        _ => "Context window"
    };

    public static string Note(SideModelSlot slot, (string? Token, int? Window) selected) => slot switch
    {
        SideModelSlot.ServiceTier => "tier  " + (selected.Token is null ? "not set" : DisplayCase.Token(selected.Token)),
        SideModelSlot.Speed => "speed  " + (selected.Token is null ? "not set" : DisplayCase.Token(selected.Token)),
        _ => "context  " + (selected.Window is int window ? ContextWindowSelection.Format(window) : "not set")
    };

    /// <summary>
    /// A bare word cycles through the model's values and back to unset; a
    /// value must be one the model lists. Unset sends no tier or speed and
    /// uses the model's first declared context budget.
    /// </summary>
    public static bool TryResolve(
        ApprovalSlotArguments.Request request,
        ModelSettings model,
        string? serviceTier,
        string? speed,
        int? contextWindow,
        string noun,
        out (string? Token, int? Window) selected,
        out string error)
    {
        selected = default;
        error = string.Empty;
        var label = Label(request.Slot);
        if (request.Slot == SideModelSlot.Context)
        {
            var windows = model.ContextWindows;
            if (windows.Count < 2)
            {
                error = "The " + noun + " has one context budget.";
                return false;
            }

            if (request.Token is null)
            {
                // Unset is the first budget, so cycling past the last budget returns to unset.
                var index = IndexOf(windows, contextWindow ?? windows[0]);
                var next = windows[(index + 1) % windows.Count];
                selected = (null, next == windows[0] ? null : next);
                return true;
            }

            if (!ContextWindowSelection.TryParse(request.Token, out var window) || !windows.Contains(window))
            {
                error = label + " is not available for the " + noun + ". Available: "
                    + string.Join(", ", windows.Select(ContextWindowSelection.Format));
                return false;
            }

            selected = (null, window);
            return true;
        }

        var tokens = request.ServiceTier ? model.ServiceTiers : model.Speeds;
        if (tokens.Count == 0)
        {
            error = label + " is not available for the " + noun + ".";
            return false;
        }

        if (request.Token is null)
        {
            selected = (CatalogSlots.Next(request.ServiceTier ? serviceTier : speed, tokens), null);
            return true;
        }

        if (CatalogToken.IsUnset(request.Token))
        {
            return true;
        }

        if (!CatalogToken.TryNormalize(request.Token, out var token) || !CatalogSlots.Contains(tokens, token))
        {
            error = label + " is not available for the " + noun + ". Available: unset, " + string.Join(", ", tokens);
            return false;
        }

        selected = (token, null);
        return true;
    }

    /// <summary>
    /// Applies the selected value to the slot the command named, leaving the
    /// other two untouched. <paramref name="withTier"/>, <paramref name="withSpeed"/>,
    /// and <paramref name="withContext"/> build the changed settings.
    /// </summary>
    public static T Apply<T>(
        SideModelSlot slot,
        (string? Token, int? Window) selected,
        Func<string?, T> withTier,
        Func<string?, T> withSpeed,
        Func<int?, T> withContext) => slot switch
    {
        SideModelSlot.ServiceTier => withTier(selected.Token),
        SideModelSlot.Speed => withSpeed(selected.Token),
        _ => withContext(selected.Window)
    };

    private static int IndexOf(IReadOnlyList<int> windows, int window)
    {
        for (var index = 0; index < windows.Count; index++)
        {
            if (windows[index] == window)
            {
                return index;
            }
        }

        return -1;
    }
}
