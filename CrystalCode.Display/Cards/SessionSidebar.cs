using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Cards;

internal static class SessionSidebar
{
    internal static int Width(int columns) => Math.Clamp(columns / 3, 28, 44);

    internal static IReadOnlyList<PaintLine> Attach(
        IReadOnlyList<PaintLine> transcript, IReadOnlyList<TodoBarItem> items, int width,
        ShellChrome chrome, bool session, bool showTodos, int page = 0, int todoSpacing = 1,
        SidebarTabs? available = null, string? detail = null, IEnumerable<SidebarSection>? sections = null)
    {
        var content = width - 5;
        var rows = new List<PaintLine>();
        available ??= new(false, false);
        available.PageCounter = null;
        var active = available.Active(session, detail);
        var tabs = PaintLine.Blank;
        foreach (var (name, label, start) in available.Positions(width))
        {
            var gap = start - 4 - tabs.Plain.Length;
            tabs = Join(tabs, PaintLine.Colored(active == name ? Theme.Semantic("sidebarHeading", $"bold {Theme.Accent}") : Theme.Muted,
                new string(' ', gap) + label));
        }
        var rule = PaintLine.Colored(Theme.Semantic("sidebarBorder", Theme.Rule), new string('─', content));
        rows.Add(tabs);
        rows.Add(rule);
        if (active == "Session")
        {
            AddSession();
        }
        else if (active != "Todos" && sections is not null)
        {
            foreach (var section in sections)
            {
                Section(section.Title, section.Fields);
            }
        }
        if (active != "Todos")
        {
            var capacity = Math.Max(1, transcript.Count - 2);
            if (rows.Count > transcript.Count)
            {
                var pages = SessionPages(rows, capacity);
                var current = page % pages.Count;
                rows = [PageHeader(current, pages.Count), rule, .. pages[current]];
            }
        }
        else if (!showTodos || items.Count == 0)
        {
            rows.Add(PaintLine.Colored(Theme.Muted, showTodos ? "No tasks yet" : "Hidden · /todos bar on"));
        }
        else
        {
            var capacity = Math.Max(1, transcript.Count - 3);
            var pages = (items.Count - 1) / capacity + 1;
            var current = page % pages;
            if (pages > 1)
            {
                rows[0] = PageHeader(current, pages);
            }
            AddTodos(rows, items, content, current * capacity, transcript.Count, todoSpacing);
        }
        var border = PaintLine.Colored(Theme.Semantic("sidebarBorder", Theme.Rule), " │  ");
        var result = transcript.ToArray();
        for (var i = 0; i < result.Length; i++)
        {
            var body = i < rows.Count ? rows[i] : PaintLine.Blank;
            result[i] = Join(result[i], Join(border, body.Fit(content)).WithBackground(Theme.SidebarBg, width));
        }
        return result;

        void AddSession()
        {
            Section("Current session",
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
            Section("Context",
                ("Used", used.StartsWith("CTX ", StringComparison.Ordinal) ? used[4..] : used),
                ("Tokens", tokens.EndsWith(" CTX", StringComparison.Ordinal) ? tokens[..^4] : tokens),
                ("Capacity", tokens.Contains('/') ? "" : chrome.ContextWindow.Replace("Context ", "", StringComparison.Ordinal)));
            Section("Session tokens",
                ("Input", Amount(chrome.SessionInput)),
                ("Output", Amount(chrome.SessionOutput)),
                ("Total", Amount(chrome.SessionTotal)));
            Section("Last request tokens",
                ("Input", Amount(chrome.RequestInput)),
                ("Output", Amount(chrome.RequestOutput)),
                ("Total", Amount(chrome.RequestTotal)));
            Section("Last request cache",
                ("Hit rate", chrome.RequestCacheHitRate is { } hit ? FormattableString.Invariant($"{hit:0.##}%") : ""),
                ("Read", Amount(chrome.RequestCacheRead)),
                ("Write", Amount(chrome.RequestCacheWrite)),
                ("Miss", Amount(chrome.RequestCacheMiss)));
            Section("Session cache",
                ("Hit rate", chrome.SessionCacheHitRate is { } rate ? FormattableString.Invariant($"{rate:0.##}%") : ""),
                ("Read", Amount(chrome.SessionCacheRead)),
                ("Write", Amount(chrome.SessionCacheWrite)),
                ("Miss", Amount(chrome.SessionCacheMiss)));
            Section("Workspace and session", ("Root", chrome.WorkspaceRoot), ("ID", chrome.SessionId));
            Section("Activity",
                ("Status", chrome.Activity),
                ("Elapsed", chrome.Elapsed),
                ("Tools", chrome.ToolCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("Queued", chrome.Queued.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("Agents", chrome.AgentsEnabled ? $"{chrome.AgentsRunning} running, {chrome.AgentsQueued} queued" : "Off"));
        }

        PaintLine PageHeader(int current, int count)
        {
            var number = $"{current + 1}/{count}";
            var onRule = tabs.Plain.Length + number.Length >= content;
            available.PageCounter = (onRule ? 1 : 0, width - 1 - number.Length, width - 1);
            if (onRule)
            {
                rule = PaintLine.Colored(Theme.Semantic("sidebarBorder", Theme.Rule), new string('─', content - number.Length - 1) + " " + number);
                rows[1] = rule;
                return tabs;
            }
            var counter = PaintLine.Colored(Theme.Muted, number.PadLeft(content - TextWidth.Measure(tabs.Plain)));
            return Join(tabs, counter);
        }

        static string WithoutPrefix(string value, string prefix) =>
            value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;

        // Scoped usage labels put the formatted count before the scope name.
        static string Amount(string value)
        {
            var end = value.IndexOf(' ');
            return end >= 0 ? value[..end] : value;
        }

        void Section(string title, params (string Label, string Value)[] fields)
        {
            if (fields.All(field => string.IsNullOrWhiteSpace(field.Value)))
            {
                return;
            }
            if (rows.Count > 2)
            {
                rows.Add(PaintLine.Blank);
            }
            rows.Add(PaintLine.Colored(Theme.Semantic("sidebarHeading", $"bold {Theme.User}"), title));
            foreach (var (label, value) in fields)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }
                var prefix = (label + ":").PadRight(10);
                var text = TerminalText.SanitizeLine(value);
                var budget = content - prefix.Length;
                var lines = TextWidth.Wrap(text, budget);
                rows.Add(Join(PaintLine.Colored(Theme.Muted, prefix), PaintLine.Colored(Theme.Chrome, lines[0])));
                foreach (var line in lines.Skip(1))
                {
                    rows.Add(PaintLine.Colored(Theme.Chrome, line).Indent(prefix.Length));
                }
            }
        }
    }

    // Keep usage labels with their section so request and session totals stay distinct.
    private static List<List<PaintLine>> SessionPages(List<PaintLine> rows, int capacity)
    {
        var pages = new List<List<PaintLine>>();
        var start = 2;
        while (start < rows.Count)
        {
            var end = Math.Min(start + capacity, rows.Count);
            if (end < rows.Count)
            {
                var gap = rows.LastIndexOf(PaintLine.Blank, end, end - start);
                if (gap > start)
                {
                    end = gap;
                }
            }
            pages.Add(rows.GetRange(start, end - start));
            start = end;
            if (start < rows.Count && rows[start] == PaintLine.Blank)
            {
                start++;
            }
        }
        return pages;
    }

    private static void AddTodos(List<PaintLine> rows, IReadOnlyList<TodoBarItem> items, int width, int start, int height, int spacing)
    {
        if (height > 3)
        {
            var done = items.Count(item => item.Mark == "x");
            var count = $"  {done}/{items.Count}";
            var track = Math.Max(1, width - count.Length);
            var filled = track * done / items.Count;
            rows.Add(Join(PaintLine.Colored(Theme.Ok, new string('━', filled)),
                PaintLine.Colored(Theme.Muted, new string('─', track - filled) + count)));
        }
        // Give each task a row before spending spare height on gaps and wrapping.
        var available = height - rows.Count;
        var visible = Math.Min(available, items.Count - start);
        var spare = available - visible;
        var gap = visible > 1 ? Math.Min(spacing, spare / (visible - 1)) : 0;
        spare -= gap * (visible - 1);
        if (spare > 0)
        {
            rows.Add(PaintLine.Blank);
            spare--;
        }
        var budget = width - 4;
        for (var i = 0; i < visible; i++)
        {
            for (var line = 0; i > 0 && line < gap; line++)
            {
                rows.Add(PaintLine.Blank);
            }
            var item = items[start + i];
            var (symbol, color) = item.Mark switch
            {
                "x" => ("[x]", Theme.Ok),
                "~" => ("[~]", Theme.Accent),
                "-" => ("[-]", Theme.Muted),
                _ => ("[ ]", Theme.Muted)
            };
            var style = item.Mark switch
            {
                "~" => $"bold {Theme.Accent}",
                "x" or "-" => Theme.Muted,
                _ => Theme.Chrome
            };
            var text = TerminalText.SanitizeLine(item.Content);
            var end = TextWidth.FitEnd(text, 0, text.Length, budget);
            var wrap = end < text.Length && spare > 0;
            if (wrap)
            {
                var space = text.LastIndexOf(' ', end);
                if (space >= end / 2)
                {
                    end = space;
                }
            }
            var first = wrap ? text[..end] : TextWidth.Truncate(text, budget);
            rows.Add(Join(PaintLine.Colored(color, symbol + " "), PaintLine.Colored(style, first)));
            if (wrap)
            {
                rows.Add(PaintLine.Colored(style, "    " + TextWidth.Truncate(text[end..].TrimStart(), budget)));
                spare--;
            }
        }
    }

    private static PaintLine Join(PaintLine left, PaintLine right) =>
        new(left.Markup + right.Markup, left.Plain + right.Plain);
}
