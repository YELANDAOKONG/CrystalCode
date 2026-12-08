using CrystalCode.Engine.Sessions;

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
}
