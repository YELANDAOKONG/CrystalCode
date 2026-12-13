using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Cards;

internal static class SessionSidebar
{
    internal static int Width(int columns) => Math.Clamp(columns / 3, 28, 44);

    internal static IReadOnlyList<PaintLine> Attach(
        IReadOnlyList<PaintLine> transcript, IReadOnlyList<TodoBarItem> items, int width, int limit,
        ShellChrome chrome, bool session, bool showTodos)
    {
        var content = width - 5;
        var rows = new List<PaintLine>();
        var tabs = Join(PaintLine.Colored(session ? Theme.Muted : $"bold {Theme.Accent}", "Todos"),
            PaintLine.Colored(session ? $"bold {Theme.Accent}" : Theme.Muted, "   Session"));
        rows.Add(Join(tabs, PaintLine.Colored(Theme.Muted, new string(' ', content - 16) + "×")));
        rows.Add(PaintLine.Colored(Theme.Rule, new string('─', content)));
        if (session)
        {
            Section("Current session",
                ("Topic", chrome.Topic),
                ("Model", chrome.Model),
                ("Provider", chrome.Provider),
                ("Mode", string.IsNullOrEmpty(chrome.CustomMode) ? chrome.PlanMode ? "Plan" : "Work" : chrome.CustomMode),
                ("Approval", chrome.Approval),
                ("Thinking", chrome.Thinking.StartsWith("Think ", StringComparison.Ordinal) ? chrome.Thinking[6..] : chrome.Thinking));
            var used = chrome.ContextUsed;
            var tokens = chrome.ContextTokens;
            Section("Context",
                ("Used", used.StartsWith("CTX ", StringComparison.Ordinal) ? used[4..] : used),
                ("Tokens", tokens.EndsWith(" CTX", StringComparison.Ordinal) ? tokens[..^4] : tokens),
                ("Capacity", tokens.Contains('/') ? "" : chrome.ContextWindow.Replace("Context ", "", StringComparison.Ordinal)));
            Section("Workspace", ("Root", chrome.WorkspaceRoot));
        }
        else if (!showTodos || items.Count == 0)
        {
            rows.Add(PaintLine.Colored(Theme.Muted, showTodos ? "No tasks yet" : "Hidden · /todos bar on"));
        }
        else
        {
            AddTodos(rows, items, content, limit, transcript.Count);
        }
        var border = PaintLine.Colored(Theme.Rule, " │  ");
        var result = transcript.ToArray();
        for (var i = 0; i < result.Length; i++)
        {
            var body = i < rows.Count ? rows[i] : PaintLine.Blank;
            if (i == result.Length - 1 && i > rows.Count)
            {
                body = PaintLine.Colored(Theme.Muted, "F12 switch · F10 close");
            }
            result[i] = Join(result[i], Join(border, body.Fit(content)));
        }
        return result;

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
            rows.Add(PaintLine.Colored($"bold {Theme.User}", title));
            foreach (var (label, value) in fields)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }
                var prefix = (label + ":").PadRight(10);
                var text = TerminalText.SanitizeLine(value);
                var budget = content - prefix.Length;
                var end = TextWidth.FitEnd(text, 0, text.Length, budget);
                rows.Add(Join(PaintLine.Colored(Theme.Muted, prefix), PaintLine.Colored(Theme.Chrome, text[..end])));
                if (end < text.Length)
                {
                    rows.Add(PaintLine.Colored(Theme.Chrome, TextWidth.Truncate(text[end..], budget)).Indent(prefix.Length));
                }
            }
        }
    }

    private static void AddTodos(List<PaintLine> rows, IReadOnlyList<TodoBarItem> items, int width, int limit, int height)
    {
        var done = items.Count(item => item.Mark == "x");
        var count = $"  {done}/{items.Count}";
        var track = Math.Max(1, width - count.Length);
        var filled = track * done / items.Count;
        rows.Add(Join(PaintLine.Colored(Theme.Ok, new string('━', filled)),
            PaintLine.Colored(Theme.Muted, new string('─', track - filled) + count)));
        var visible = Math.Min(limit, items.Count);
        var available = height - rows.Count;
        if (visible + (visible < items.Count ? 1 : 0) > available)
        {
            visible = Math.Max(0, available - 1);
        }
        var spare = available - visible - (visible < items.Count ? 1 : 0);
        if (spare > 0)
        {
            rows.Add(PaintLine.Blank);
            spare--;
        }
        var gaps = spare >= visible - 1;
        if (gaps)
        {
            spare -= visible - 1;
        }
        var budget = width - 3;
        for (var i = 0; i < visible; i++)
        {
            if (gaps && i > 0)
            {
                rows.Add(PaintLine.Blank);
            }
            var item = items[i];
            var (symbol, color) = item.Mark switch
            {
                "x" => ("✓", Theme.Ok),
                "~" => ("●", Theme.Accent),
                "-" => ("×", Theme.Muted),
                _ => ("○", Theme.Muted)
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
            rows.Add(Join(PaintLine.Colored(color, symbol + "  "), PaintLine.Colored(style, first)));
            if (wrap)
            {
                rows.Add(PaintLine.Colored(style, "   " + TextWidth.Truncate(text[end..].TrimStart(), budget)));
                spare--;
            }
        }
        if (items.Count > visible)
        {
            rows.Add(PaintLine.Colored(Theme.Muted, $"+{items.Count - visible} more · /todos"));
        }
    }

    private static PaintLine Join(PaintLine left, PaintLine right) =>
        new(left.Markup + right.Markup, left.Plain + right.Plain);
}
