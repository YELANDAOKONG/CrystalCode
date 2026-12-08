using System.Diagnostics.CodeAnalysis;

using Crystal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Resolves the model a side model command names. A bare model name is looked
/// up under the side model's own provider, or the session provider when it has
/// none. A failure names <paramref name="command"/> instead of <c>/model</c>.
/// </summary>
internal static class SideModelPicker
{
    public static bool TryResolve(
        HarnessSettings settings,
        string? currentProvider,
        string selectionText,
        string command,
        [NotNullWhen(true)] out ModelSelection? selection,
        out string error)
    {
        var provider = currentProvider is null ? settings.Provider : new ProviderName(currentProvider);
        if (ModelSelection.TryResolve(settings.Catalog, provider, selectionText, out selection, out error)
            && selection is not null)
        {
            return true;
        }

        selection = null;

        error = (error ?? string.Empty).Replace("/model", command, StringComparison.Ordinal);
        return false;
    }
}
