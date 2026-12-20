using CrystalCode.Engine.Configuration;

using Crystal;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Resolves a side model's thinking command: a bare word cycles the gear,
/// a value must be one the model allows.
/// </summary>
internal static class ThinkingSelectionResolver
{
    public static bool TryResolve(
        ModelSettings model,
        ThinkingSelection current,
        string? effort,
        string noun,
        out ThinkingSelection selection,
        out string error)
    {
        selection = current;
        error = string.Empty;
        if (!model.Thinking)
        {
            error = "The " + noun + " does not support thinking.";
            return false;
        }

        if (effort is null)
        {
            selection = ThinkingSelection.Next(current, model);
            return true;
        }

        ThinkingSelection parsed;
        try
        {
            parsed = ThinkingSelection.Parse(effort);
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }

        if (parsed == ThinkingSelection.Off && !model.ThinkingCanDisable)
        {
            error = "The " + noun + " cannot disable thinking.";
            return false;
        }

        if (parsed.Value != "session"
            && parsed != ThinkingSelection.Default
            && parsed != ThinkingSelection.Off
            && !model.AllowsEffort(parsed.Value))
        {
            error = $"Thinking effort '{parsed.Value}' is not available for the {noun}.";
            return false;
        }

        selection = parsed;
        return true;
    }
}
