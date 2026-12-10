using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Arguments;

/// <summary>
/// Parses <c>/web</c>: show the web tool settings, turn the tools on or off,
/// select the search provider, and configure automatic fallback. The command
/// takes no key, so a key never reaches a command line or the prompt history.
/// </summary>
public static class WebToolArguments
{
    public const string Usage =
        "Web command must be /web, /web on|off, /web provider [name], /web fallback on|off, or /web fallback order <names>.";

    public enum Action
    {
        Show,
        Providers,
        On,
        Off,
        Provider,
        FallbackOn,
        FallbackOff,
        FallbackOrder
    }

    /// <summary>Gets whether the command only reports: a bare <c>/web</c> or <c>/web provider</c>.</summary>
    public static bool IsReport(string? argument) =>
        string.IsNullOrWhiteSpace(argument)
        || string.Equals(argument.Trim(), "provider", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses <paramref name="argument"/>. Provider names are checked against the registered backends by the caller.</summary>
    public static bool TryParse(
        string? argument,
        out Action action,
        out IReadOnlyList<string> names,
        out string error)
    {
        action = Action.Show;
        names = [];
        error = string.Empty;
        var words = (argument ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return true;
        }

        switch (words[0].ToLowerInvariant())
        {
            case "on" when words.Length == 1:
                action = Action.On;
                return true;
            case "off" when words.Length == 1:
                action = Action.Off;
                return true;
            case "provider" when words.Length == 1:
                action = Action.Providers;
                return true;
            case "provider" when words.Length == 2 && WebToolSettings.IsValidName(words[1]):
                action = Action.Provider;
                names = [words[1].ToLowerInvariant()];
                return true;
            case "fallback" when words.Length == 2 && words[1].Equals("on", StringComparison.OrdinalIgnoreCase):
                action = Action.FallbackOn;
                return true;
            case "fallback" when words.Length == 2 && words[1].Equals("off", StringComparison.OrdinalIgnoreCase):
                action = Action.FallbackOff;
                return true;
            case "fallback" when words.Length >= 3 && words[1].Equals("order", StringComparison.OrdinalIgnoreCase):
                action = Action.FallbackOrder;
                return TryFallbackNames(words[2..], out names, out error);
            default:
                error = Usage;
                return false;
        }
    }

    /// <summary>One line per field, for <c>/web</c> with no argument.</summary>
    public static string Format(WebToolSettings settings, IReadOnlyList<string> available)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(available);
        var provider = settings.Provider ?? available.FirstOrDefault() ?? "none";
        var order = settings.FallbackOrder.Count == 0 ? "every other provider" : string.Join(", ", settings.FallbackOrder);
        return "Web tools  " + (settings.Enabled ? "on" : "off")
            + "\nProvider  " + provider
            + "\nFallback  " + (settings.Fallback ? "on" : "off") + ", order " + order
            + "\nAvailable  " + (available.Count == 0 ? "none" : string.Join(", ", available));
    }

    // Names may be separated by spaces or commas: "alpha beta" or "alpha,beta".
    private static bool TryFallbackNames(string[] words, out IReadOnlyList<string> names, out string error)
    {
        var parsed = words
            .SelectMany(static word => word.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(static word => word.ToLowerInvariant())
            .ToArray();
        names = parsed;
        error = string.Empty;
        if (parsed.Length == 0 || parsed.Any(static name => !WebToolSettings.IsValidName(name)))
        {
            error = Usage;
            return false;
        }

        return true;
    }
}
