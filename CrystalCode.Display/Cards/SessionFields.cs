using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Cards;

internal static class SessionFields
{
    internal static IEnumerable<SidebarSection> Sections(ShellChrome chrome, IReadOnlyList<TodoBarItem>? todos = null)
    {
        var now = chrome.ReplayTime ?? DateTimeOffset.UtcNow;
        var details = chrome.Details;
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
            ("Left", chrome.ContextFraction.HasValue ? WithoutPrefix(chrome.ContextLeft, "CTX ").Replace(" Left", "", StringComparison.Ordinal) : ""),
            ("Remaining", chrome.RemainingTokens),
            ("Estimator", chrome.EstimatorName),
            ("Fallback from", chrome.EstimatorFallbackFrom),
            ("Next launch", chrome.EstimatorNextLaunch),
            ("Compact at", chrome.CompactionLimitText),
            ("Headroom", chrome.CompactionHeadroomText),
            ("Compactions", $"{details.Compactions}"),
            ("Last compact", LocalTime(details.LastCompaction)),
            ("Compact time", Duration(details.CompactionDuration)),
            ("Capacity", tokens.Contains('/') ? "" : chrome.ContextWindow.Replace("Context ", "", StringComparison.Ordinal)));
        yield return new("Session tokens",
            ("Input", Amount(chrome.SessionInput)),
            ("Output", Amount(chrome.SessionOutput)),
            ("Reasoning", Amount(chrome.SessionReasoning.Length > 0 ? chrome.SessionReasoning : details.ReportedReasoning)),
            ("Total", Amount(chrome.SessionTotal)));
        yield return new("Last request tokens",
            ("Input", Amount(chrome.RequestInput)),
            ("Output", Amount(chrome.RequestOutput)),
            ("Reasoning", Amount(chrome.RequestReasoning)),
            ("Total", Amount(chrome.RequestTotal)));
        yield return new("Last request cache",
            ("Hit rate", Percent(chrome.RequestCacheHitRate)),
            ("Input", Amount(chrome.LastCache.Input)),
            ("Miss rate", Percent(chrome.LastCache.MissRate)),
            ("Write 5m", Amount(chrome.LastCache.Write5m)),
            ("Write 1h", Amount(chrome.LastCache.Write1h)),
            ("Read", Amount(chrome.RequestCacheRead)),
            ("Write", Amount(chrome.RequestCacheWrite)),
            ("Miss", Amount(chrome.RequestCacheMiss)));
        yield return new("Session cache",
            ("Hit rate", Percent(chrome.SessionCacheHitRate)),
            ("Requests", chrome.TotalCache.Requests),
            ("Reported", chrome.TotalCache.Coverage),
            ("Input", Amount(chrome.TotalCache.Input)),
            ("Miss rate", Percent(chrome.TotalCache.MissRate)),
            ("Write 5m", Amount(chrome.TotalCache.Write5m)),
            ("Write 1h", Amount(chrome.TotalCache.Write1h)),
            ("Read", Amount(chrome.SessionCacheRead)),
            ("Write", Amount(chrome.SessionCacheWrite)),
            ("Miss", Amount(chrome.SessionCacheMiss)));
        yield return new("Workspace and session", ("Root", chrome.WorkspaceRoot), ("ID", chrome.SessionId));
        yield return new("Activity",
            ("Status", chrome.Activity),
            ("Elapsed", chrome.Elapsed),
            ("Tools", chrome.ToolCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Queued", chrome.Queued.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("Progress", chrome.Progress),
            ("Tool", chrome.ActiveTools),
            ("Request", chrome.RequestStarted is { } request ? ProgressElapsed.Format(now - request) : ""),
            ("Estimate", chrome.TokenEstimate),
            ("Todos", todos is { Count: > 0 } ? $"{todos.Count(item => item.Mark == "x")}/{todos.Count}" : ""),
            ("Completed", chrome.AgentsEnabled ? $"{chrome.AgentsCompleted} agents" : ""),
            ("Pursue", chrome.PursueStatus),
            ("Checks", chrome.PursueChecks?.ToString() ?? ""),
            ("Continues", chrome.PursueContinuations?.ToString() ?? ""),
            ("Agents", chrome.AgentsEnabled ? $"{chrome.AgentsRunning} running, {chrome.AgentsQueued} queued" : "Off"));
        yield return new("Session",
            ("Started", LocalTime(details.Started)),
            ("Duration", details.Started is { } start ? ProgressElapsed.Format(now - start) : ""),
            ("Turns", $"{details.Turns}"),
            ("Model calls", $"{details.ModelCalls}"),
            ("Tool calls", $"{details.ToolCalls}"));
        yield return new("Models",
            ("Approval", details.Approval ?? ""),
            ("Extended", details.Extended ?? ""),
            ("Compact", details.Compaction ?? ""),
            ("Image", details.Image ?? ""),
            ("Audio", details.Audio ?? ""),
            ("Video", details.Video ?? ""),
            ("Document", details.Document ?? ""));
        yield return new("Capabilities",
            ("Skills", On(details.Skills)),
            ("Plugins", Count(details.Plugins)),
            ("MCP servers", Count(details.McpServers)),
            ("MCP tools", Count(details.McpTools)),
            ("External", Count(details.External)),
            ("Work tools", $"{details.WorkTools}"),
            ("Plan tools", $"{details.PlanTools}"),
            ("Agents", On(chrome.AgentsEnabled)),
            ("Global rules", On(details.GlobalRules)),
            ("Project rules", On(details.ProjectRules)));
        yield return new("Performance",
            ("First token", Duration(details.FirstToken)),
            ("Duration", Duration(details.RequestDuration)),
            ("Output speed", Speed(details.OutputRate)),
            ("Avg speed", Speed(details.AverageRate)),
            ("Retries", $"{details.Retries}"));
        yield return new("Tool outcomes",
            ("Success rate", details.SuccessRate is { } rate ? FormattableString.Invariant($"{rate:0.##}%") : ""),
            ("Succeeded", $"{details.Succeeded}"),
            ("Failed", $"{details.Failed}"),
            ("Rejected", $"{details.Rejected}"));
    }

    private static string LocalTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private static string Speed(double? rate) => rate is { } value ? FormattableString.Invariant($"{value:0.#} t/s") : "";

    private static string Duration(TimeSpan? duration)
    {
        if (duration is not { } elapsed)
        {
            return "";
        }
        return elapsed.TotalSeconds < 1
            ? FormattableString.Invariant($"{elapsed.TotalMilliseconds:0.#} ms")
            : FormattableString.Invariant($"{elapsed.TotalSeconds:0.##} s");
    }

    private static string Percent(decimal? value) => value is { } rate ? FormattableString.Invariant($"{rate:0.##}%") : "";

    private static string Count(int? value) => value?.ToString() ?? "Off";

    private static string On(bool enabled) => enabled ? "On" : "Off";

    private static string WithoutPrefix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;

    // Scoped usage labels put the formatted count before the scope name.
    private static string Amount(string value)
    {
        var end = value.IndexOf(' ');
        return end >= 0 ? value[..end] : value;
    }
}
