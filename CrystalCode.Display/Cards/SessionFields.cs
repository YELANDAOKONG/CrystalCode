using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Cards;

internal static class SessionFields
{
    internal static IEnumerable<SidebarSection> Sections(ShellChrome chrome)
    {
        yield return new("Current session",
            ("Topic", chrome.Topic),
            ("Model", chrome.Model),
            ("Provider", chrome.Provider),
            ("Mode", string.IsNullOrEmpty(chrome.CustomMode) ? chrome.PlanMode ? "Plan" : "Work" : chrome.CustomMode),
            ("Approval", chrome.Approval),
            ("Thinking", WithoutPrefix(chrome.Thinking, "Think ")),
            ("Tier", WithoutPrefix(chrome.ServiceTier, "Tier ")),
            ("Speed", WithoutPrefix(chrome.Speed, "Speed ")),
            ("Prompts", chrome.PromptSet),
            ("Next", WithoutPrefix(chrome.Pending, "Next: ")));
        var used = chrome.ContextUsed;
        var tokens = chrome.ContextTokens;
        yield return new("Context",
            ("Progress bar", chrome.ContextFraction.HasValue ? "Bar" : ""),
            ("Used", used.StartsWith("CTX ", StringComparison.Ordinal) ? used[4..] : used),
            ("Tokens", tokens.EndsWith(" CTX", StringComparison.Ordinal) ? tokens[..^4] : tokens),
            ("Capacity", tokens.Contains('/') ? "" : chrome.ContextWindow.Replace("Context ", "", StringComparison.Ordinal)));
        yield return new("Session tokens",
            ("Input", Amount(chrome.SessionInput)),
            ("Output", Amount(chrome.SessionOutput)),
            ("Total", Amount(chrome.SessionTotal)));
        yield return new("Last request tokens",
            ("Input", Amount(chrome.RequestInput)),
            ("Output", Amount(chrome.RequestOutput)),
            ("Total", Amount(chrome.RequestTotal)));
        yield return new("Last request cache",
            ("Hit rate", chrome.RequestCacheHitRate is { } hit ? FormattableString.Invariant($"{hit:0.##}%") : ""),
            ("Read", Amount(chrome.RequestCacheRead)),
            ("Write", Amount(chrome.RequestCacheWrite)),
            ("Miss", Amount(chrome.RequestCacheMiss)));
        yield return new("Session cache",
            ("Hit rate", chrome.SessionCacheHitRate is { } rate ? FormattableString.Invariant($"{rate:0.##}%") : ""),
            ("Read", Amount(chrome.SessionCacheRead)),
            ("Write", Amount(chrome.SessionCacheWrite)),
            ("Miss", Amount(chrome.SessionCacheMiss)));
        yield return new("Workspace and session", ("Root", chrome.WorkspaceRoot), ("ID", chrome.SessionId));
        yield return new("Activity",
            ("Status", chrome.Activity),
            ("Elapsed", chrome.Elapsed),
            ("Tools", chrome.ToolCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Queued", chrome.Queued.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Agents", chrome.AgentsEnabled ? $"{chrome.AgentsRunning} running, {chrome.AgentsQueued} queued" : "Off"));
    }

    private static string WithoutPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;

    // Scoped usage labels put the formatted count before the scope name.
    private static string Amount(string value)
    {
        var end = value.IndexOf(' ');
        return end >= 0 ? value[..end] : value;
    }
}
