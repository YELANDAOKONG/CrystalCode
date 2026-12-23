using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Display.Cards;

internal static class SessionSidebar
{
    internal static int Width(int columns) => Math.Clamp(columns / 3, 28, 44);

    internal static IReadOnlyList<PaintLine> Attach(
        IReadOnlyList<PaintLine> transcript, IReadOnlyList<TodoBarItem> items, int width,
        ShellChrome chrome, bool session, bool showTodos, int page = 0, int todoSpacing = 1,
        SidebarTabs? available = null, string? detail = null, IEnumerable<SidebarSection>? sections = null,
        SessionSidebarOptions? options = null)
    {
        var content = width - 5;
        var rows = new List<PaintLine>();
        available ??= new(false, false);
        available.PageCounter = null;
        available.SectionRows.Clear();
        var headings = new Dictionary<PaintLine, string>();
        var active = available.Active(session, detail);
        var settings = active == "Session" && options is not null ? options : SessionSidebarOptions.Default;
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
            var groups = settings.Ordered(SessionFields.Sections(chrome, items)).ToArray();
            var paired = new HashSet<string>();
            foreach (var group in groups)
            {
                var pair = group.Title switch
                {
                    "Session tokens" or "Last request tokens" => "Tokens",
                    "Session cache" or "Last request cache" => "Cache",
                    _ => null
                };
                if (settings.Compact && pair is not null)
                {
                    if (paired.Contains(pair))
                    {
                        continue;
                    }
                    var tokens = pair == "Tokens";
                    var sessionGroup = groups.First(item => item.Title == (tokens ? "Session tokens" : "Session cache"));
                    var last = groups.First(item => item.Title == (tokens ? "Last request tokens" : "Last request cache"));
                    var request = VisibleFields(last);
                    var totals = VisibleFields(sessionGroup);
                    if (request.Length > 0 && totals.Length > 0 && SessionUsageTable.Fits(request, totals, content))
                    {
                        paired.Add(pair);
                        if (Heading(pair, SessionUsageTable.Columns(content)))
                        {
                            rows.AddRange(SessionUsageTable.Rows(sessionGroup, request, totals, content));
                        }
                        continue;
                    }
                }
                Section(group.Title, VisibleFields(group));
            }
            if (rows.Count == 2)
            {
                rows.Add(PaintLine.Colored(Theme.Muted, "No fields to show · F4"));
            }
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
                var pages = SessionPages(rows, capacity, headings);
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
            if (settings.Folding && headings.TryGetValue(body, out var title))
            {
                available.SectionRows[i] = title;
            }
            result[i] = Join(result[i], Join(border, body.Fit(content)).WithBackground(Theme.SidebarBg, width));
        }
        return result;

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

        (string Label, string Value)[] VisibleFields(SidebarSection group) =>
            group.Fields.Where(field => !string.IsNullOrWhiteSpace(field.Value)
                && settings.Visible(group.Title, field.Label)).ToArray();

        bool Heading(string title, string? columns = null)
        {
            if (rows.Count > 2)
            {
                for (var gap = 0; gap < settings.Spacing; gap++)
                {
                    rows.Add(PaintLine.Blank);
                }
            }
            var folded = settings.Folding && settings.Collapsed?.Contains(title) == true;
            var marker = !settings.Folding ? "" : folded ? "▸ " : "▾ ";
            var heading = PaintLine.Colored(Theme.Semantic("sidebarHeading", $"bold {Theme.User}"), marker + title);
            if (!folded && columns is not null)
            {
                heading = Join(heading, PaintLine.Colored(Theme.Muted, columns.PadLeft(content - heading.Plain.Length)));
            }
            headings[heading] = title;
            rows.Add(heading);
            return !folded;
        }

        void Section(string title, params (string Label, string Value)[] fields)
        {
            if (fields.All(field => string.IsNullOrWhiteSpace(field.Value)) || !Heading(title))
            {
                return;
            }
            foreach (var (label, value) in fields)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }
                if (title == "Context" && label == "Progress bar" && chrome.ContextFraction is { } fraction)
                {
                    var filled = (int)Math.Round(content * fraction, MidpointRounding.AwayFromZero);
                    rows.Add(Join(PaintLine.Colored(Theme.Accent, new string('━', filled)),
                        PaintLine.Colored(Theme.Rule, new string('─', content - filled))));
                    continue;
                }
                var prefix = (label + ": ").PadRight(10);
                var text = TerminalText.SanitizeLine(value);
                var budget = content - prefix.Length;
                var lines = TextWidth.Wrap(text, budget);
                var color = (active, title, label) switch
                {
                    ("Session", "Context", "Estimator") => chrome.EstimatorColor(),
                    ("Session", "Context", "Headroom") => chrome.CompactionHeadroomColor(),
                    _ => Theme.Chrome
                };
                rows.Add(Join(PaintLine.Colored(Theme.Muted, prefix), PaintLine.Colored(color, lines[0])));
                foreach (var line in lines.Skip(1))
                {
                    rows.Add(PaintLine.Colored(color, line).Indent(prefix.Length));
                }
            }
        }
    }

    // Keep usage labels with their section so request and session totals stay distinct.
    private static List<List<PaintLine>> SessionPages(List<PaintLine> rows, int capacity,
        Dictionary<PaintLine, string> headings)
    {
        var pages = new List<List<PaintLine>>();
        var start = 2;
        while (start < rows.Count)
        {
            var end = Math.Min(start + capacity, rows.Count);
            if (end < rows.Count && rows[end] != PaintLine.Blank && rows[end - 1] != PaintLine.Blank)
            {
                var next = rows.FindLastIndex(end, end - start, headings.ContainsKey);
                if (next > start)
                {
                    end = next;
                }
            }
            var stop = end;
            while (stop > start && rows[stop - 1] == PaintLine.Blank)
            {
                stop--;
            }
            pages.Add(rows.GetRange(start, stop - start));
            start = end;
            while (start < rows.Count && rows[start] == PaintLine.Blank)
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
