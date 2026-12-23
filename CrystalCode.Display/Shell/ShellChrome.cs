using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Shell;

/// <summary>
/// Persistent chrome fields for one session: status bar and progress row.
/// </summary>
public sealed class ShellChrome
{
    private static readonly string[] DropSlots = ["total", "elapsed", "prompt", "model", "path"];
    private const string PendingSlot = "pending";
    private const string StatusSeparator = "  ·  ";
    private int _spinnerFrame;
    private DateTimeOffset _lastSpinner;
    private string _progress = string.Empty;
    private string _activity = string.Empty;
    private DateTimeOffset _progressStarted;
    private string _elapsedLabel = string.Empty;

    public string Model { get; set; } = string.Empty;

    public string Provider { get; set; } = string.Empty;

    public string SessionId { get; set; } = string.Empty;

    /// <summary>The session topic for the <c>topic</c> field, or empty.</summary>
    public string Topic { get; set; } = string.Empty;

    public string WorkspaceRoot { get; set; } = string.Empty;

    public bool PlanMode { get; set; }

    public string? CustomMode { get; set; }

    public string Approval { get; set; } = string.Empty;

    /// <summary>
    /// When off, the approval mode uses the chrome color whatever the theme sets.
    /// </summary>
    public bool ApprovalColors { get; set; } = true;

    public string Thinking { get; set; } = string.Empty;

    public string ServiceTier { get; set; } = string.Empty;

    public string Speed { get; set; } = string.Empty;

    public string ContextWindow { get; set; } = string.Empty;

    public string PromptSet { get; set; } = string.Empty;

    public string Usage { get; set; } = "CTX --";

    public string UsageTotal { get; set; } = string.Empty;

    public bool CustomStatusLine { get; set; }

    public IReadOnlyList<string> StatusLineFields { get; set; } = [];

    public IReadOnlyList<StatusFieldRule> StatusLineRules { get; set; } = [];

    /// <summary>Custom fields to hide first, in this order, when the line does not fit.</summary>
    public IReadOnlyList<string> StatusLineDropOrder { get; set; } = [];

    /// <summary>
    /// Formats names the operator chose, such as the prompt set and a custom
    /// mode, before they are shown. The default leaves them as written.
    /// </summary>
    public Func<string, string> NameFormat { get; set; } = static name => name;

    /// <summary>Formats a chosen name; an empty name stays empty.</summary>
    public string Name(string name) => name.Length == 0 ? name : NameFormat(name);

    public IReadOnlyDictionary<string, string> PluginFields { get; set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Text of the <c>approval-*</c> and <c>extended-*</c> custom fields. A
    /// reviewer that is off has no entries, so its fields occupy no cell.
    /// </summary>
    public IReadOnlyDictionary<string, string> ReviewerFields { get; set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    internal SessionDetails Details { get; set; } = new();
    internal CacheDetails LastCache { get; set; } = new();
    internal CacheDetails TotalCache { get; set; } = new();
    internal string RemainingTokens { get; set; } = "";
    internal string RequestReasoning { get; set; } = "";
    internal string SessionReasoning { get; set; } = "";
    internal string ActiveTools { get; set; } = "";
    internal int AgentsCompleted { get; set; }
    internal DateTimeOffset? RequestStarted { get; set; }

    internal double? ContextFraction { get; set; }

    internal string EstimatorName { get; set; } = "";
    internal bool EstimatorFallback { get; set; }
    internal string EstimatorFallbackFrom { get; set; } = "";
    internal string EstimatorNextLaunch { get; set; } = "";
    internal string StatusTokenEstimate { get; set; } = "";
    internal int CompactionLimit { get; set; }
    internal string CompactionLimitText => CompactionLimit > 0 ? CompactTokens(CompactionLimit) : "";
    internal long? CompactionHeadroom { get; set; }
    internal bool CompactionHeadroomEstimated { get; set; }
    internal string CompactionHeadroomText => CompactionHeadroom is long room
        ? (CompactionHeadroomEstimated ? "~" : "") + CompactTokens(room) : "";
    internal (int Used, int Limit)? ModelBudget { get; set; }
    internal (int Used, int Limit)? ToolBudget { get; set; }
    internal int BackgroundBashRunning { get; set; }
    internal (int Completed, int Total)? TodoProgress { get; set; }
    internal (int Reused, int Total)? AttachmentUploadReuse { get; set; }

    public string ContextUsed { get; set; } = "CTX --";

    public string ContextLeft { get; set; } = "CTX -- Left";

    public string ContextTokens { get; set; } = "-- CTX";

    public string RequestInput { get; set; } = string.Empty;

    public string RequestOutput { get; set; } = string.Empty;

    public string RequestTotal { get; set; } = string.Empty;

    public string SessionInput { get; set; } = string.Empty;

    public string SessionOutput { get; set; } = string.Empty;

    public string SessionTotal { get; set; } = string.Empty;

    public decimal? RequestCacheHitRate { get; set; }

    public string RequestCacheRead { get; set; } = string.Empty;

    public string RequestCacheWrite { get; set; } = string.Empty;

    public string RequestCacheMiss { get; set; } = string.Empty;

    public string SessionCacheInput { get; set; } = string.Empty;

    public decimal? SessionCacheHitRate { get; set; }

    public decimal? SessionCacheMissRate { get; set; }

    public string SessionCacheRead { get; set; } = string.Empty;

    public string SessionCacheWrite { get; set; } = string.Empty;

    public string SessionCacheMiss { get; set; } = string.Empty;

    public string PursueStatus { get; set; } = string.Empty;

    public int? PursueChecks { get; set; }

    public int? PursueContinuations { get; set; }

    /// <summary>
    /// Status-bar activity. Tool names come from the model, so the text is
    /// reduced to one clean line.
    /// </summary>
    public string Activity
    {
        get => _activity;
        set => _activity = TerminalText.SanitizeLine(value ?? string.Empty);
    }

    internal DateTimeOffset? ReplayTime { get; set; }

    public string Progress
    {
        get => _progress;
        set
        {
            var next = TerminalText.SanitizeLine(value ?? string.Empty);
            if (string.Equals(_progress, next, StringComparison.Ordinal))
            {
                return;
            }

            _progress = next;
            _progressStarted = ReplayTime ?? default;
            _elapsedLabel = string.IsNullOrWhiteSpace(next)
                ? string.Empty
                : ProgressElapsed.Format(TimeSpan.Zero);
        }
    }

    public void ReplaceProgress(string progress)
    {
        _progress = TerminalText.SanitizeLine(progress ?? string.Empty);
    }

    public string TokenEstimate { get; set; } = string.Empty;

    public int ToolCount { get; set; }

    public string Elapsed { get; set; } = string.Empty;

    public int Queued { get; set; }

    /// <summary>Whether child Agents are on, for the <c>agents</c> field.</summary>
    public bool AgentsEnabled { get; set; } = true;

    /// <summary>Child Agent runs in progress, for the <c>agents-running</c> field.</summary>
    public int AgentsRunning { get; set; }

    /// <summary>Child Agent runs waiting for a slot, for the <c>agents-running</c> field.</summary>
    public int AgentsQueued { get; set; }

    /// <summary>
    /// Settings chosen during a turn that apply on the next turn, as one
    /// label such as <c>Next: Plan, Approval Full</c>. Empty when none wait.
    /// The active values stay in their own fields.
    /// </summary>
    public string Pending { get; set; } = string.Empty;

    private string ModeLabel =>
        string.IsNullOrEmpty(CustomMode) ? PlanMode ? "Plan" : "Work" : Name(CustomMode);

    private string ModeColor =>
        !string.IsNullOrEmpty(CustomMode) ? Theme.Custom : PlanMode ? Theme.Plan : Theme.Work;

    /// <summary>The first 8 characters of the session id; the full id is in <c>/status</c>.</summary>
    private string ShortSessionId => SessionId.Length <= 8 ? SessionId : SessionId[..8];

    private string ApprovalColor => ApprovalColors ? Theme.ForApproval(Approval) : Theme.Chrome;

    public PaintLine StatusLine(int width)
    {
        var items = new List<(string Plain, string Markup, string Slot)>();

        if (CustomStatusLine)
        {
            AddCustomItems(items, width);
            AddPending(items);
            return FitStatusLine(items, width, IndexOfCustomDroppable);
        }

        if (!string.IsNullOrWhiteSpace(Approval))
        {
            items.Add((Approval, $"[{ApprovalColor}]{MarkupText.Escape(Approval)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(Thinking))
        {
            items.Add((Thinking, $"[{ValueColor("thinking", Thinking)}]{MarkupText.Escape(Thinking)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(ServiceTier))
        {
            items.Add((ServiceTier, $"[{ValueColor("tier", ServiceTier)}]{MarkupText.Escape(ServiceTier)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(Speed))
        {
            items.Add((Speed, $"[{ValueColor("speed", Speed)}]{MarkupText.Escape(Speed)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(ContextWindow))
        {
            items.Add((ContextWindow, $"[{WindowColor(ContextWindow)}]{MarkupText.Escape(ContextWindow)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(PromptSet))
        {
            var promptName = Name(PromptSet);
            var prompt = "Prompt " + promptName;
            items.Add((prompt, $"[{Theme.ForValue("prompt-set", promptName)}]{MarkupText.Escape(prompt)}[/]", "prompt"));
        }

        if (!string.IsNullOrWhiteSpace(Activity))
        {
            var activityPlain = "• " + Activity;
            items.Add((activityPlain, $"[{Theme.Accent}]{MarkupText.Escape(activityPlain)}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(Model))
        {
            items.Add((Model, $"[{Theme.ForValue("model", Model, Theme.User)}]{MarkupText.Escape(Model)}[/]", "model"));
        }

        if (!string.IsNullOrWhiteSpace(WorkspaceRoot))
        {
            var shortPath = PathDisplay.Shorten(WorkspaceRoot);
            items.Add((shortPath, $"[{Theme.ForStatus("path", Theme.Muted)}]{MarkupText.Escape(shortPath)}[/]", "path"));
        }

        items.Add((Usage, UsageMarkup(), "keep"));
        if (!string.IsNullOrWhiteSpace(UsageTotal))
        {
            items.Add((UsageTotal, $"[{Theme.ForStatus("total", Theme.Chrome)}]{MarkupText.Escape(UsageTotal)}[/]", "total"));
        }

        if (ToolCount > 0)
        {
            var toolStr = ToolCount == 1 ? "1 Tool" : $"{ToolCount} Tools";
            items.Add((toolStr, $"[{Theme.ForStatus("tools", Theme.Chrome)}]{toolStr}[/]", "keep"));
        }

        if (!string.IsNullOrWhiteSpace(Elapsed))
        {
            items.Add((Elapsed, $"[{Theme.ForStatus("elapsed", Theme.Chrome)}]{MarkupText.Escape(Elapsed)}[/]", "elapsed"));
        }

        if (Queued > 0)
        {
            var queueStr = $"Queued {Queued}";
            items.Add((queueStr, $"[{Theme.Warning} bold]{queueStr}[/]", "keep"));
        }

        AddPending(items);
        return FitStatusLine(items, width, IndexOfDroppable);
    }

    // Shown on every status line, custom or not, so the operator always sees
    // that a choice made during the turn has not applied yet.
    private void AddPending(List<(string Plain, string Markup, string Slot)> items)
    {
        if (!string.IsNullOrWhiteSpace(Pending))
        {
            items.Add((Pending, $"[{Theme.Warning}]{MarkupText.Escape(Pending)}[/]", PendingSlot));
        }
    }

    private void AddCustomItems(List<(string Plain, string Markup, string Slot)> items, int width)
    {
        foreach (var field in StatusLineFields)
        {
            if (RuleFor(field) is { HideBelow: { } hideBelow } && width < hideBelow)
            {
                continue;
            }

            var value = field switch
            {
                "approval" => Approval,
                "thinking" => Thinking,
                "tier" => ServiceTier,
                "speed" => Speed,
                "context-window" => ContextWindow,
                "prompt-set" => string.IsNullOrWhiteSpace(PromptSet)
                    ? string.Empty
                    : "Prompt " + Name(PromptSet),
                "activity" => string.IsNullOrWhiteSpace(Activity) ? string.Empty : "• " + Activity,
                "model" => Model,
                "provider" => Provider,
                "mode" => ModeLabel,
                "session-id" => ShortSessionId,
                "topic" => Topic,
                "workspace" => string.IsNullOrWhiteSpace(WorkspaceRoot)
                    ? string.Empty
                    : PathDisplay.Shorten(WorkspaceRoot),
                "context-used" => ContextUsed,
                "context-left" => ContextLeft,
                "context-tokens" => ContextTokens,
                "token-estimator" => EstimatorName.Length == 0 ? ""
                    : $"Est {EstimatorName}{(EstimatorFallback ? " (fallback)" : "")}",
                "streaming-token-estimate" => StatusTokenEstimate,
                "context-compaction-headroom" => CompactionHeadroom.HasValue ? $"Compact in {CompactionHeadroomText}" : "",
                "request-input" => RequestInput,
                "request-output" => RequestOutput,
                "request-total" => RequestTotal,
                "request-cache-input" => LastCacheLabel(LastCache.Input, "Last Cache"),
                "request-cache-hit-rate" => CacheRate("Last Cache Hit", RequestCacheHitRate),
                "request-cache-read" => LastCacheLabel(RequestCacheRead),
                "request-cache-write" => LastCacheLabel(RequestCacheWrite),
                "request-cache-miss" => LastCacheLabel(RequestCacheMiss),
                "request-cache-miss-rate" => CacheRate("Last Cache Miss Rate", LastCache.MissRate),
                "session-input" => SessionInput,
                "session-output" => SessionOutput,
                "session-total" => SessionTotal,
                "session-cache-input" => SessionCacheInput,
                "session-cache-hit-rate" => SessionCacheHitRate is { } rate
                    ? FormattableString.Invariant($"Cache Hit {rate:0.0}%")
                    : string.Empty,
                "session-cache-miss-rate" => SessionCacheMissRate is { } missRate
                    ? FormattableString.Invariant($"Cache Miss Rate {missRate:0.0}%")
                    : string.Empty,
                "session-cache-read" => SessionCacheRead,
                "session-cache-write" => SessionCacheWrite,
                "session-cache-miss" => SessionCacheMiss,
                "attachment-upload-reuse" => AttachmentUploadReuse is { } uploads
                    ? $"Uploads Reused {uploads.Reused}/{uploads.Total}" : "",
                "tools" => ToolCount switch { 0 => string.Empty, 1 => "1 Tool", _ => $"{ToolCount} Tools" },
                "turn-model-budget" => BudgetLabel("Calls", ModelBudget),
                "turn-tool-budget" => BudgetLabel("Tools", ToolBudget),
                "elapsed" => Elapsed,
                "request-first-token" => Details.FirstToken is { } first
                    ? FormattableString.Invariant($"First Token {first.TotalSeconds:0.##}s") : "",
                "request-output-rate" => Details.OutputRate is { } ratePerSecond
                    ? FormattableString.Invariant($"{ratePerSecond:0.#} tok/s") : "",
                "queued" => Queued > 0 ? $"Queued {Queued}" : string.Empty,
                "bash-running" => BackgroundBashRunning > 0 ? $"Bash {BackgroundBashRunning} Running" : "",
                "todo-progress" => TodoProgress is { } todos ? $"Todo {todos.Completed}/{todos.Total}" : "",
                "agents" => AgentsEnabled ? "Agents On" : "Agents Off",
                "agents-running" => AgentsRunningText(),
                "pursue-status" => PursueStatus,
                "pursue-checks" => PursueChecks is int checks
                    ? FormattableString.Invariant($"Pursue Checks {checks:N0}")
                    : string.Empty,
                "pursue-continuations" => PursueContinuations is int continuations
                    ? FormattableString.Invariant($"Pursue Continuations {continuations:N0}")
                    : string.Empty,
                _ => ReviewerFields.TryGetValue(field, out var reviewer) ? reviewer : PluginField(field)
            };
            if (!string.IsNullOrWhiteSpace(value))
            {
                var color = field switch
                {
                    "approval" => ApprovalColor,
                    "context-used" => ContextColor(value, left: false),
                    "context-left" => ContextColor(value, left: true),
                    "thinking" => ValueColor("thinking", value),
                    "tier" => ValueColor("tier", value),
                    "speed" => ValueColor("speed", value),
                    "context-window" => WindowColor(value),
                    "prompt-set" => ValueColor("prompt-set", value),
                    "topic" => Theme.ForValue("topic", value),
                    "model" => Theme.ForValue("model", value),
                    "provider" => Theme.ForValue("provider", value),
                    "mode" => Theme.ForValue("mode", value, ModeColor),
                    "request-input" or "session-input" => Theme.ForStatus("input", Theme.Chrome),
                    "request-output" or "session-output" => Theme.ForStatus("output", Theme.Chrome),
                    "request-total" or "session-total" => Theme.ForStatus("total", Theme.Chrome),
                    "session-cache-hit-rate" => Theme.ForValue(field, value, Theme.ForStatus(field, Theme.Chrome), (double?)SessionCacheHitRate),
                    "session-cache-miss-rate" => Theme.ForValue(field, value, Theme.ForStatus(field, Theme.Chrome), (double?)SessionCacheMissRate),
                    "session-cache-input" => Theme.ForStatus(field, Theme.Chrome),
                    "session-cache-read" or "session-cache-write" or "session-cache-miss" => Theme.ForStatus(field, Theme.Chrome),
                    "token-estimator" => EstimatorColor(),
                    "context-compaction-headroom" => CompactionHeadroomColor(),
                    "request-cache-hit-rate" => Theme.ForValue(field, value, Theme.ForStatus(field, Theme.Chrome), (double?)RequestCacheHitRate),
                    "request-cache-miss-rate" => Theme.ForValue(field, value, Theme.ForStatus(field, Theme.Chrome), (double?)LastCache.MissRate),
                    "workspace" => Theme.ForStatus("path", Theme.Chrome),
                    "tools" => Theme.ForStatus("tools", Theme.Chrome),
                    "elapsed" => Theme.ForStatus("elapsed", Theme.Chrome),
                    "agents" => ValueColor("agents", value),
                    "agents-running" => Theme.ForStatus("agents-running", Theme.Accent),
                    _ => Theme.ForStatus(field, ReviewerColor(field, value))
                };
                items.Add((value, $"[{color}]{MarkupText.Escape(value)}[/]", field));
            }
        }
    }

    internal string EstimatorColor() =>
        Theme.ForValue("token-estimator", EstimatorName, Theme.ForStatus("token-estimator", Theme.Chrome));

    internal string CompactionHeadroomColor() => Theme.ForValue("context-compaction-headroom",
        CompactionHeadroom is long room ? CompactTokens(room) : "",
        Theme.ForStatus("context-compaction-headroom", Theme.Chrome), CompactionHeadroom);

    private static string LastCacheLabel(string value, string prefix = "Last") => value.Length == 0 ? "" : $"{prefix} {value}";

    private static string CacheRate(string label, decimal? rate) => rate is { } percent
        ? FormattableString.Invariant($"{label} {percent:0.0}%") : "";

    private static string BudgetLabel(string label, (int Used, int Limit)? budget) => budget is { } value
        ? $"{label} {value.Used}/{value.Limit}" : "";

    private static string CompactTokens(long tokens) => tokens switch
    {
        >= 1_000_000 => FormattableString.Invariant($"{tokens / 1_000_000d:0.#}M"),
        >= 1_000 => FormattableString.Invariant($"{tokens / 1_000d:0.#}K"),
        _ => FormattableString.Invariant($"{tokens}")
    };

    // Blank while Agents are off or idle, so the field occupies no cell.
    private string AgentsRunningText()
    {
        if (!AgentsEnabled || AgentsRunning + AgentsQueued == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (AgentsRunning > 0)
        {
            parts.Add($"{AgentsRunning} Running");
        }

        if (AgentsQueued > 0)
        {
            parts.Add($"{AgentsQueued} Queued");
        }

        return "Agents " + string.Join(", ", parts);
    }

    /// <summary>
    /// Keep the context gauge style scoped to the context percentage.
    /// </summary>
    private string UsageMarkup()
    {
        const string Divider = " / ";
        var split = Usage.IndexOf(StatusSeparator, StringComparison.Ordinal);
        var context = split < 0 ? Usage : Usage[..split];
        var markup = $"[{ContextColor(context, left: false)}]{MarkupText.Escape(context)}[/]";
        if (split < 0)
        {
            return markup;
        }

        markup += $"[{Theme.Rule}]{StatusSeparator}[/]";
        var tail = Usage[(split + StatusSeparator.Length)..];
        var divide = tail.IndexOf(Divider, StringComparison.Ordinal);
        if (divide < 0)
        {
            return markup + $"[{Theme.Chrome}]{MarkupText.Escape(tail)}[/]";
        }

        return markup
            + $"[{Theme.ForStatus("input", Theme.Chrome)}]{MarkupText.Escape(tail[..divide])}[/]"
            + $"[{Theme.Rule}]{Divider}[/]"
            + $"[{Theme.ForStatus("output", Theme.Chrome)}]{MarkupText.Escape(tail[(divide + Divider.Length)..])}[/]";
    }

    /// <summary>
    /// Style for a context text such as <c>CTX ~7.6%</c> or <c>CTX 92.4% Left</c>.
    /// A "left" text is turned into used percent first, so one theme range
    /// colors both. Text without a percentage uses chrome.
    /// </summary>
    private static string ContextColor(string text, bool left)
    {
        var percentIndex = text.IndexOf('%', StringComparison.Ordinal);
        if (percentIndex < 0)
        {
            return Theme.Chrome;
        }

        var start = text.LastIndexOf(' ', percentIndex) + 1;
        if (!double.TryParse(
                text[start..percentIndex].TrimStart('~'),
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,
                out var percent))
        {
            return Theme.Chrome;
        }

        return Theme.ForContext(left ? 100 - percent : percent);
    }

    // A reviewer field reads "Reviewer <value>", "Reviewer Think <value>", or
    // "Extended Trigger <value>", so the theme rule sees the value alone. A
    // field's own gauge wins; without one it follows the main status line's.
    private static string ReviewerColor(string field, string text)
    {
        var (shared, words) = field switch
        {
            "approval-provider" or "extended-provider" => ("provider", 1),
            "approval-model" or "extended-model" => ("model", 1),
            "approval-thinking" or "extended-thinking" => ("thinking", 2),
            "approval-tier" or "extended-tier" => ("tier", 2),
            "approval-speed" or "extended-speed" => ("speed", 2),
            "approval-context" or "extended-context" => ("context-window", 2),
            "extended-trigger" or "extended-primary" => (null, 2),
            _ => (null, 0)
        };
        if (words == 0)
        {
            return Theme.Chrome;
        }

        var parts = text.Split(' ', words + 1);
        return Theme.ForReviewerValue(field, shared, parts.Length > words ? parts[words] : text);
    }

    /// <summary>
    /// Style for a status text such as <c>Think High</c>, <c>Tier Priority</c>,
    /// <c>Speed Fast</c>, <c>Context 200K</c>, or <c>Prompt Review</c>. A theme
    /// rule sees the value alone, so the label word is removed first.
    /// </summary>
    private static string ValueColor(string gauge, string text)
    {
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return Theme.ForValue(gauge, space < 0 ? text : text[(space + 1)..]);
    }

    /// <summary>
    /// Style for <c>Context 200K</c>. A from/to rule sees the window in tokens
    /// (<c>200K</c> is 200000, <c>1.5M</c> is 1500000); a match or regex rule
    /// sees the text <c>200K</c>.
    /// </summary>
    private static string WindowColor(string text)
    {
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        var value = space < 0 ? text : text[(space + 1)..];
        return Theme.ForValue("context-window", value, null, WindowTokens(value));
    }

    private static double? WindowTokens(string value)
    {
        var scale = 1.0;
        var digits = value;
        if (digits.EndsWith('K') || digits.EndsWith('k'))
        {
            scale = 1_000;
            digits = digits[..^1];
        }
        else if (digits.EndsWith('M') || digits.EndsWith('m'))
        {
            scale = 1_000_000;
            digits = digits[..^1];
        }

        return double.TryParse(
            digits,
            System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture,
            out var count)
            ? count * scale
            : null;
    }

    private string PluginField(string name)
    {
        if (PluginFields is null
            || string.IsNullOrEmpty(name)
            || !PluginFields.TryGetValue(name, out var value)
            || string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var line = TerminalText.SanitizeLine(value);
        return TextWidth.Truncate(line, 64);
    }

    private StatusFieldRule? RuleFor(string field) =>
        StatusLineRules.FirstOrDefault(rule => rule.Field == field);

    private static PaintLine FitStatusLine(
        List<(string Plain, string Markup, string Slot)> items,
        int width,
        Func<List<(string Plain, string Markup, string Slot)>, int> indexOfDroppable)
    {
        var sepMarkup = $"[{Theme.Rule}]{StatusSeparator}[/]";

        var fullPlain = "  " + string.Join(StatusSeparator, items.Select(x => x.Plain));
        if (TextWidth.Measure(fullPlain) <= width)
        {
            var fullMarkup = "  " + string.Join(sepMarkup, items.Select(x => x.Markup));
            return new PaintLine(fullMarkup, fullPlain);
        }

        while (TextWidth.Measure("  " + string.Join(StatusSeparator, items.Select(x => x.Plain))) > width)
        {
            var dropIndex = indexOfDroppable(items);
            if (dropIndex < 0)
            {
                break;
            }

            items.RemoveAt(dropIndex);
        }

        var fittedPlain = "  " + string.Join(StatusSeparator, items.Select(x => x.Plain));
        var fittedMarkup = "  " + string.Join(sepMarkup, items.Select(x => x.Markup));
        if (TextWidth.Measure(fittedPlain) <= width)
        {
            return new PaintLine(fittedMarkup, fittedPlain);
        }

        var clipped = TextWidth.Truncate(fittedPlain, width);
        return new PaintLine(ClipStatusMarkup(fittedMarkup, clipped), clipped);
    }

    // Status fields and separators use flat color spans. TextWidth already
    // chose a grapheme boundary, so walk only the corresponding UTF-16 prefix.
    private static string ClipStatusMarkup(string markup, string clipped)
    {
        var length = Math.Max(0, clipped.Length - 3);
        var end = 0;
        var styled = false;
        for (var visible = 0; visible < length;)
        {
            var ch = markup[end];
            if (ch is '[' or ']' && end + 1 < markup.Length && markup[end + 1] == ch)
            {
                end += 2;
            }
            else if (ch == '[')
            {
                styled = markup[end + 1] != '/';
                end = markup.IndexOf(']', end) + 1;
                continue;
            }
            else
            {
                end++;
            }
            visible++;
        }
        return markup[..end] + (styled ? "[/]" : "") + clipped[length..];
    }

    /// <summary>
    /// Custom line order: fields in the drop order go first, then the rest from
    /// the end of the line. A keep field never goes.
    /// </summary>
    private int IndexOfCustomDroppable(List<(string Plain, string Markup, string Slot)> items)
    {
        bool Keeps(string field) => field == PendingSlot || RuleFor(field) is { Keep: true };
        foreach (var field in StatusLineDropOrder)
        {
            var index = items.FindIndex(item => item.Slot == field);
            if (index >= 0)
            {
                return index;
            }
        }

        return items.FindLastIndex(item => !Keeps(item.Slot));
    }

    private static int IndexOfDroppable(List<(string Plain, string Markup, string Slot)> items)
    {
        foreach (var slot in DropSlots)
        {
            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (items[i].Slot == slot)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    public bool SpinnerDue(DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(Progress)
        && (_lastSpinner == default || now - _lastSpinner >= ProgressSpinner.Interval);

    public void TickSpinner(DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(Progress))
        {
            _spinnerFrame = 0;
            _lastSpinner = default;
            _progressStarted = default;
            _elapsedLabel = string.Empty;
            return;
        }

        if (_progressStarted == default)
        {
            _progressStarted = now;
        }

        _elapsedLabel = ProgressElapsed.Format(now - _progressStarted);

        if (_lastSpinner == default)
        {
            _lastSpinner = now;
            return;
        }

        if (now - _lastSpinner < ProgressSpinner.Interval)
        {
            return;
        }

        _spinnerFrame++;
        _lastSpinner = now;
    }

    public PaintLine ProgressLine(int width)
    {
        if (string.IsNullOrWhiteSpace(Progress))
        {
            return PaintLine.Blank;
        }

        var glyph = ProgressSpinner.Frame(_spinnerFrame);
        var prefix = "  " + glyph + "  ";
        var elapsed = string.IsNullOrEmpty(_elapsedLabel)
            ? ProgressElapsed.Format(TimeSpan.Zero)
            : _elapsedLabel;
        var suffix = " · " + elapsed;
        if (!string.IsNullOrWhiteSpace(TokenEstimate))
        {
            suffix += " · " + TokenEstimate;
        }
        var prefixWidth = TextWidth.Measure(prefix);
        var suffixWidth = TextWidth.Measure(suffix);
        if (prefixWidth + suffixWidth >= width)
        {
            return PaintLine.Colored(
                Theme.Accent,
                TextWidth.Truncate(prefix + suffix, width));
        }

        var caption = Progress;
        var captionBudget = width - prefixWidth - suffixWidth;
        if (TextWidth.Measure(caption) > captionBudget)
        {
            caption = TextWidth.Truncate(caption, captionBudget);
        }

        var plain = prefix + caption + suffix;
        var markup = "  "
            + $"[{Theme.Accent}]{MarkupText.Escape(glyph)}[/]  "
            + $"[{Theme.Accent} bold]{MarkupText.Escape(caption)}[/]"
            + $"[{Theme.Rule}] · [/]"
            + $"[{Theme.Muted}]{MarkupText.Escape(elapsed)}[/]";
        if (!string.IsNullOrWhiteSpace(TokenEstimate))
        {
            markup += $"[{Theme.Rule}] · [/][{Theme.Muted}]{MarkupText.Escape(TokenEstimate)}[/]";
        }

        return new PaintLine(markup, plain);
    }
}
