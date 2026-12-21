using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Transcript;

public sealed partial class TranscriptLog
{
    private readonly Dictionary<(int, string), bool> _overrides = [];
    private readonly List<FoldTarget> _targets = [];
    private readonly Dictionary<TranscriptEntry, (int Indent, string? Border, IReadOnlyList<PaintLine> Lines)> _bodyCache = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Title, string Label, string Color, int Indent), IReadOnlyList<PaintLine>> _headers = [];
    private readonly HashSet<int> _spacedEntries = [];
    private int _bodyWidth;
    private int? _activeStart;
    private const int NestingColumns = 2;
    private int _liveIndent;
    private bool _hideLive;

    private const int FadeMilliseconds = 120;
    private int _fadeIndex = -1;
    private long _fadeUntil;
    internal bool FadeDue => _fadeIndex >= 0 && Environment.TickCount64 >= _fadeUntil;

    internal void FinishFade() => _fadeIndex = -1;

    private void StartFade()
    {
        if (Layout is { FadeIn: true })
        {
            _fadeIndex = _entries.Count;
            _fadeUntil = Environment.TickCount64 + FadeMilliseconds;
        }
    }

    private int FadeStart()
    {
        if (_fadeIndex < 0 || Layout is not { FadeIn: true } || Environment.TickCount64 >= _fadeUntil)
        {
            FinishFade();
            return int.MaxValue;
        }
        return EntryStart(_fadeIndex);
    }

    internal TranscriptLayout? Layout { get; private set; }
    internal IReadOnlyList<FoldTarget> Targets => _targets;

    internal void Configure(TranscriptLayout layout)
    {
        if (Layout?.ChildNotes != layout.ChildNotes)
        {
            foreach (var key in _overrides.Keys.Where(key => key.Item2 == "Notes").ToArray())
            {
                _overrides.Remove(key);
            }
        }
        Layout = layout;
        _syntaxViewport = null;
        _cachedWidth = 0;
    }

    internal void SetActive(bool active)
    {
        _activeStart = active ? _entries.Count : null;
        _syntaxViewport = null;
        _cachedWidth = 0;
    }

    internal void Toggle(FoldTarget target)
    {
        _overrides[target.Key] = !target.Open;
        _syntaxViewport = null;
        _cachedWidth = 0;
    }

    private void ResetFolds()
    {
        FinishFade();
        _activeStart = null;
        _targets.Clear();
        _overrides.Clear();
        _headers.Clear();
        _bodyCache.Clear();
        _hideLive = false;
        _liveIndent = 0;
    }

    private IReadOnlyList<PaintLine> Body(TranscriptEntry entry, int width, int indent = 0, string? border = null)
    {
        if (_bodyCache.TryGetValue(entry, out var cached) && cached.Indent == indent && cached.Border == border)
        {
            return cached.Lines;
        }
        var body = border is null
            ? RenderEntry(entry, width - indent)
            : PanelLines.TryCreate(entry.Kind, entry.Text, width - indent, border) ?? [];
        if (indent > 0)
        {
            body = body.Select(line => line.Indent(indent)).ToArray();
        }
        _bodyCache[entry] = (indent, border, body);
        return body;
    }

    // A pass can be replayed after the result. Keep the most recent owner for
    // each ID, even across unrelated notices. Never infer ownership from adjacency.
    private Dictionary<int, List<int>> CollectToolEffects(out HashSet<int> paired)
    {
        var owners = new Dictionary<string, int>(StringComparer.Ordinal);
        var effects = new Dictionary<int, List<int>>();
        paired = [];
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (string.IsNullOrEmpty(entry.CallId))
            {
                continue;
            }
            if (entry.Kind == TranscriptKind.Tool)
            {
                owners[entry.CallId] = i;
                continue;
            }
            if (!owners.TryGetValue(entry.CallId, out var owner))
            {
                continue;
            }
            if (!effects.TryGetValue(owner, out var items))
            {
                items = [];
                effects.Add(owner, items);
            }
            items.Add(i);
            paired.Add(i);
        }
        return effects;
    }

    private void BuildLayout(int width, TranscriptLayout layout)
    {
        _targets.Clear();
        _hideLive = false;
        _liveIndent = 0;
        _spacedEntries.Clear();
        var count = _entries.Count;
        var thinking = _liveKind == TranscriptKind.Thinking && _live.Length > 0 && VerboseThinking;
        var tail = count + (thinking ? 1 : 0);
        var effects = CollectToolEffects(out var paired);
        var steps = new List<List<int>>();
        var runs = new List<List<List<int>>>();
        var latestTool = -1;
        var latestThought = -1;

        // Ownership is independent of visibility. Only visible steps participate in runs.
        for (var i = 0; i < tail; i++)
        {
            if (paired.Contains(i))
            {
                continue;
            }
            var entry = i < count ? _entries[i] : new TranscriptEntry(TranscriptKind.Thinking, "");
            if (entry.Kind == TranscriptKind.Tool)
            {
                if (!VerboseCalls && !Effects(i).Any(VisibleEffect))
                {
                    continue;
                }
                if (layout.ToolGrouping != "each" && steps.Count > 0 && IsTool(steps[^1][0]))
                {
                    steps[^1].Add(i);
                    continue;
                }
                latestTool = i;
            }
            else if (entry.Kind == TranscriptKind.Thinking && VerboseThinking)
            {
                latestThought = i;
            }
            else
            {
                if (entry.Kind == TranscriptKind.Thinking
                    || HidesApproval(entry.Kind, entry.Review) || Body(entry, width).Count == 0)
                {
                    continue;
                }
                steps = [];
                continue;
            }
            if (steps.Count == 0)
            {
                runs.Add(steps);
            }
            steps.Add([i]);
        }

        var starts = runs.ToDictionary(run => run[0][0]);
        var rows = new int[count];
        for (var i = 0; i < count; i++)
        {
            if (!paired.Contains(i) && !IsTool(i) && _entries[i].Kind != TranscriptKind.Thinking)
            {
                rows[i] = -1;
            }
        }

        bool IsTool(int index) => index < count && _entries[index].Kind == TranscriptKind.Tool;
        IReadOnlyList<int> Effects(int index) => effects.TryGetValue(index, out var items) ? items : [];
        bool Failed(int index) => Effects(index).Any(i => _entries[i].Kind == TranscriptKind.Error);
        bool Completed(int index) => Effects(index).Any(i => _entries[i].Kind is TranscriptKind.Result or TranscriptKind.Error);
        bool VisibleEffect(int index)
        {
            var item = _entries[index];
            return !HidesApproval(item.Kind, item.Review)
                && (item.Kind != TranscriptKind.Result || item.Text.Length > 0 && TranscriptResultDisplay.ShouldRender(
                    item.Kind, item.ToolName, VerboseTools, VerboseCommands, VerboseResults));
        }

        bool Auto(string mode, int index, int latest) =>
            mode == "off" || index == latest && (mode == "earlier"
                || _activeStart is { } start && (layout.ReopenPrevious || index >= start));

        for (var i = 0; i < tail; i++)
        {
            if (starts.TryGetValue(i, out var run))
            {
                AddSpacing(i);
                var thoughts = run.Count(step => !IsTool(step[0]));
                var tools = run.Sum(step => step.Count) - thoughts;
                var stepIndent = 0;
                if (layout.Process != "off" && run.Count > 1)
                {
                    var failed = run.Any(step => step.Any(Failed));
                    var unit = VerboseCalls ? "tool call" : "activity";
                    var units = VerboseCalls ? "tool calls" : "activities";
                    var summary = $"{thoughts} thought{(thoughts == 1 ? "" : "s")} · {tools} {(tools == 1 ? unit : units)}";
                    if (!Header(i, "Process", summary, Auto(layout.Process, i, runs[^1][0][0]), failed))
                    {
                        _hideLive |= run[^1][0] == count;
                        continue;
                    }
                    stepIndent = NestingColumns;
                }
                foreach (var step in run)
                {
                    var first = step[0];
                    if (!IsTool(first))
                    {
                        var show = Header(first, "Thinking", first == count ? "Streaming" : "", Auto(layout.Thinking, first, latestThought), indent: stepIndent);
                        if (first == count)
                        {
                            _hideLive = !show;
                            _liveIndent = stepIndent;
                        }
                        else if (show)
                        {
                            AppendBody(first, indent: stepIndent);
                        }
                        continue;
                    }
                    var group = step.Count > 1 || layout.ToolGrouping == "single-group";
                    var auto = Auto(layout.Tools, first, latestTool);
                    if (group)
                    {
                        var names = VerboseCalls
                            ? string.Join(", ", step.Select(index => _entries[index].ToolName).Distinct().Take(4))
                            : "Details";
                        var pending = _activeStart is { } start && step.Any(index => index >= start && !Completed(index));
                        var summary = pending ? $"{step.Count} · Running · {names}" : $"{step.Count} · {names}";
                        if (!Header(first, "Tools", summary, auto, step.Any(Failed), indent: stepIndent))
                        {
                            continue;
                        }
                    }
                    var callIndent = stepIndent + (group ? NestingColumns : 0);
                    foreach (var index in step)
                    {
                        var call = _entries[index];
                        var quiet = !group && layout.ToolGrouping == "line";
                        var showDetails = group ? layout.Tools == "off" : auto;
                        var detail = VerboseCalls ? call.Text : string.Join(" · ", Effects(index)
                            .Where(VisibleEffect).Select(effect => _entries[effect].Kind.ToString()).Distinct());
                        if (!Header(index, "Tool", detail, showDetails, Failed(index), quiet, callIndent))
                        {
                            continue;
                        }
                        if (VerboseCalls)
                        {
                            AppendBody(index, indent: callIndent);
                        }
                        foreach (var effect in Effects(index))
                        {
                            if (VisibleEffect(effect))
                            {
                                AppendBody(effect, index, callIndent + NestingColumns);
                            }
                        }
                    }
                }
            }
            else if (i < count && rows[i] == -1)
            {
                rows[i] = 0;
                if (_entries[i].ChildNoteCount > 0)
                {
                    if (layout.ChildNotes == "hidden")
                    {
                        continue;
                    }
                    AddSpacing(i);
                    if (Header(i, "Notes", $"({_entries[i].ChildNoteCount})", layout.ChildNotes == "expanded", quiet: true))
                    {
                        AppendBody(i);
                    }
                    continue;
                }

                if (layout.ReportFolding && _entries[i].ReportTitle is { } report)
                {
                    AddSpacing(i);
                    if (Header(i, "Report", report, !layout.CollapseReports, quiet: true))
                    {
                        AppendBody(i);
                    }
                    continue;
                }

                var body = Body(_entries[i], width);
                if (body.Count == 0)
                {
                    continue;
                }
                AddSpacing(i);
                if (_entries[i].Kind == TranscriptKind.User && layout.Preview > 0 && body.Count > layout.Preview + 2)
                {
                    var open = _overrides.GetValueOrDefault((i, "Message"));
                    var total = body.Count - 2;
                    var shown = open ? total : layout.Preview;
                    var label = open ? $"▾ You · {total} lines" : $"▸ You · {shown} of {total} lines";
                    _targets.Add(new FoldTarget(i, "Message", _committedLines.Count, 1, open)
                    {
                        PreviewRows = shown + 1
                    });
                    _committedLines.Add(PanelLines.Top(TranscriptCard.BorderColor(TranscriptKind.User), label, width, TranscriptKind.User));
                    _committedLines.AddRange(body.Skip(1).Take(shown));
                    PanelLines.AppendAttachments(_committedLines, _entries[i], width, collapsed: !open);
                    _committedLines.Add(body[^1]);
                    rows[i] = _committedLines.Count - _targets[^1].Row;
                }
                else if (!_entries[i].Attachments.IsEmpty)
                {
                    var start = _committedLines.Count;
                    _committedLines.AddRange(body.Take(body.Count - 1));
                    PanelLines.AppendAttachments(_committedLines, _entries[i], width, collapsed: false);
                    _committedLines.Add(body[^1]);
                    rows[i] = _committedLines.Count - start;
                }
                else
                {
                    AppendBody(i);
                }
            }
        }
        if (_live.Length > 0 && _liveKind is not null and not TranscriptKind.Thinking)
        {
            AddSpacing(count);
        }
        _entryRows.AddRange(rows);

        // Charge the gap to the previous visible entry so scroll anchors
        // and fold targets still start on the first content row.
        void AddSpacing(int before)
        {
            if (layout.MessageSpacing == 0 || _committedLines.Count == 0)
            {
                return;
            }
            for (var previous = before - 1; previous >= 0; previous--)
            {
                if (rows[previous] <= 0)
                {
                    continue;
                }
                _spacedEntries.Add(previous);
                rows[previous] += layout.MessageSpacing;
                for (var line = 0; line < layout.MessageSpacing; line++)
                {
                    _committedLines.Add(PaintLine.Blank);
                }
                break;
            }
        }

        string ToolStatus(int index)
        {
            if (Failed(index))
            {
                return " · Failed";
            }
            if (!Completed(index))
            {
                return _activeStart is { } start && index >= start ? " · Running" : " · No result recorded";
            }
            var result = Effects(index).Last(i => _entries[i].Kind == TranscriptKind.Result);
            if (_entries[result].Text.Length == 0)
            {
                return " · No output";
            }
            return VisibleEffect(result) ? "" : " · Result hidden";
        }

        void AppendBody(int index, int? owner = null, int indent = 0)
        {
            var entry = _entries[index];
            var disclosure = owner is null && entry.Kind is (TranscriptKind.Tool or TranscriptKind.Thinking);
            var color = !disclosure ? null : Failed(index) ? Theme.Fail
                : entry.Kind == TranscriptKind.Thinking ? Theme.Semantic("thinkingBorder", Theme.Thinking)
                : Theme.Semantic("toolBorder", Theme.Accent);
            var body = Body(entry, width, indent, color);
            if (color is not null && body.Count > 0)
            {
                var title = $"▾ {entry.Kind}" + (entry.Kind == TranscriptKind.Tool ? ToolStatus(index) : "");
                _committedLines.Add(PanelLines.Top(color, title, width - indent, entry.Kind).Indent(indent));
                _committedLines.AddRange(body.Skip(1));
            }
            else
            {
                _committedLines.AddRange(body);
            }
            rows[owner ?? index] += body.Count;
        }

        bool Header(int index, string role, string detail, bool auto, bool failed = false, bool quiet = false, int indent = 0)
        {
            var open = _overrides.GetValueOrDefault((index, role), auto);
            var start = _committedLines.Count;
            // The first row of the body is itself the clickable panel header.
            if (open && (role == "Thinking" || role == "Tool" && VerboseCalls))
            {
                _targets.Add(new FoldTarget(index, role, start, 1, true, indent));
                return true;
            }
            var available = width - indent;
            var caption = !VerboseCalls ? role switch
            {
                "Tool" => "Details",
                "Tools" => "Activity",
                _ => role
            } : role;
            var title = $"{(open ? "▾" : "▸")} {caption}";
            var kind = role switch
            {
                "Thinking" => TranscriptKind.Thinking,
                "Tool" or "Tools" => TranscriptKind.Tool,
                _ => TranscriptKind.Summary
            };
            var color = failed ? Theme.Fail : kind switch
            {
                TranscriptKind.Thinking => Theme.Semantic("thinkingBorder", Theme.Thinking),
                TranscriptKind.Tool => Theme.Semantic("toolBorder", Theme.Accent),
                _ => Theme.Accent
            };
            var status = failed ? "Failed" : "";
            if (role == "Tool" && open)
            {
                detail = "";
            }
            var label = status + (failed && detail.Length > 0 ? " · " : "") + TerminalText.SanitizeLine(detail);
            if (open || quiet)
            {
                var name = $"{title}  ";
                var suffix = TextWidth.Truncate(label, Math.Max(1, available - 2 - TextWidth.Measure(name)));
                _committedLines.Add(new PaintLine($"[{color}]{name}[/][{Theme.Muted}]{MarkupText.Escape(suffix)}[/]", name + suffix).Indent(indent + 2));
            }
            else
            {
                var text = TextWidth.Truncate(label.Length == 0 ? "Show details" : label, PanelLines.ContentWidth(available));
                var key = (title, text, color, indent);
                if (!_headers.TryGetValue(key, out var card))
                {
                    card =
                    [
                        PanelLines.Top(color, title, available, kind).Indent(indent),
                        PanelLines.Body(color, role == "Tool" ? Theme.Tool : Theme.Muted, text, PanelLines.ContentWidth(available), kind).Indent(indent),
                        PanelLines.Bottom(color, available, kind).Indent(indent)
                    ];
                    _headers[key] = card;
                }
                _committedLines.AddRange(card);
            }
            var height = _committedLines.Count - start;
            _targets.Add(new FoldTarget(index, role, start, height, open, indent));
            if (index < count)
            {
                rows[index] += height;
            }
            return open;
        }
    }
}
