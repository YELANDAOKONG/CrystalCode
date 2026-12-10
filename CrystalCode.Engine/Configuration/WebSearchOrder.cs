using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Configuration;

internal static class WebSearchOrder
{
    public static (string Selected, IReadOnlyList<IWebSearchBackend> Candidates) Resolve(
        WebToolSettings settings,
        IReadOnlyList<IWebSearchBackend> backends)
    {
        var selected = settings.Provider ?? backends[0].Name;
        var primary = Find(backends, selected);
        if (primary is null)
        {
            return (selected, []);
        }

        if (!settings.Fallback)
        {
            return (selected, [primary]);
        }

        var fallbacks = settings.FallbackOrder.Count == 0
            ? backends
            : settings.FallbackOrder.Select(name => Find(backends, name)).OfType<IWebSearchBackend>();
        return (selected, [primary, .. fallbacks.Where(backend => backend != primary)]);
    }

    private static IWebSearchBackend? Find(IReadOnlyList<IWebSearchBackend> backends, string name) =>
        backends.FirstOrDefault(backend => string.Equals(backend.Name, name, StringComparison.Ordinal));
}
