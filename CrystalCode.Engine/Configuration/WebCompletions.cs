using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Plugins.Search.Interfaces;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Slash argument completions for <c>/web</c>, with the installed search
/// providers nested under <c>provider</c> and <c>fallback order</c>.
/// </summary>
public static class WebCompletions
{
    public static IReadOnlyList<SlashCompletion> For(IReadOnlyList<string> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        SlashCompletion[] names =
        [
            .. providers.Select(name => new SlashCompletion(name, "Search provider", [name]))
        ];
        return
        [
            new("on", "Turn web tools on", ["on"]),
            new("off", "Turn web tools off", ["off"]),
            new("provider", "Select the search provider", ["provider"], names),
            new(
                "fallback",
                "Turn fallback on or off, or set its order",
                ["fallback"],
                [
                    new("on", "Turn fallback on", ["on"]),
                    new("off", "Turn fallback off", ["off"]),
                    new("order", "Set the fallback order", ["order"], names)
                ])
        ];
    }

    /// <summary>
    /// The table a bare <c>/web provider</c> shows: each search provider, the
    /// selected one, its place in the fallback order, and whether a key is set.
    /// </summary>
    public static TranscriptDocument Document(
        WebToolSettings settings,
        IReadOnlyList<IPluginSearchBackend> backends,
        Func<IPluginSearchBackend, bool> hasKey)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(backends);
        ArgumentNullException.ThrowIfNull(hasKey);
        if (backends.Count == 0)
        {
            return new TranscriptDocument(
                "Search providers",
                [new("paragraph", [], [], ["No search providers are available."], 0)]);
        }

        var selected = settings.Provider ?? backends[0].Name;
        var order = settings.FallbackOrder;
        var rows = backends
            .Select(backend => (IReadOnlyList<string>)
            [
                backend.Name,
                backend.Title,
                backend.Name == selected ? "Selected" : "",
                !settings.Fallback ? "-" : FallbackPlace(backend.Name, selected, order),
                !backend.RequiresKey ? "Not needed" : hasKey(backend) ? "Set" : "Missing"
            ])
            .ToArray();
        return new TranscriptDocument(
            $"Search providers  {backends.Count}",
            [
                new("table", ["Name", "Title", "Current", "Fallback", "Key"], rows, [], 0),
                new("paragraph", [], [], ["Run /web provider <name> to select one."], 0)
            ]);
    }

    private static string FallbackPlace(string name, string selected, IReadOnlyList<string> order)
    {
        if (name == selected)
        {
            return "-";
        }

        if (order.Count == 0)
        {
            return "Yes";
        }

        var index = order.ToList().IndexOf(name);
        return index < 0 ? "No" : (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
