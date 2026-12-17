using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Shell;

/// <summary>Owns search, selection, and scrolling for the full-screen session list.</summary>
public sealed class ResumePicker(
    IReadOnlyList<ResumeOption> options,
    string? currentId,
    bool listWorkspace)
{
    private const int HeaderRows = 4;
    internal string Density { get; set; } = "comfortable";
    private int _listRows;
    private bool _grouped;
    private bool _spacious;
    private int _gap;
    private DateTime _today;
    private int EntryRows => _spacious ? 3 : 2;
    private const string Indent = "  ";
    private readonly List<ResumeOption> _options = [.. options];
    private IReadOnlyList<ResumeOption> _matches = options.Where(item => item.Group == ResumeGroup.Interactive).ToArray();
    private ResumeGroup? _filter = ResumeGroup.Interactive;
    private bool _moving;
    private ResumeGroup? _destination;
    private string? _notice;
    private readonly HashSet<string> _locked = new(StringComparer.Ordinal);

    public IReadOnlyList<string> VisibleProbeIds { get; private set; } = [];
    private bool SelectedLocked => _matches.Count > 0 && _locked.Contains(_matches[_selected].Id);

    public bool UpdateLocks(IEnumerable<string> lockedIds)
    {
        ArgumentNullException.ThrowIfNull(lockedIds);
        var next = lockedIds.Where(id => id != currentId).ToHashSet(StringComparer.Ordinal);
        if (_locked.SetEquals(next))
        {
            return false;
        }

        _locked.Clear();
        _locked.UnionWith(next);
        if (SelectedLocked)
        {
            _moving = false;
        }

        return true;
    }

    public (string Id, ResumeGroup? Destination)? PendingMove { get; private set; }
    private string _query = string.Empty;
    private int _selected;
    private int _first;
    private int _visible = 1;

    public bool Closed { get; private set; }
    public string? ChosenId { get; private set; }

    public void Handle(IInputEvent input)
    {
        _notice = null;
        if (_moving)
        {
            HandleMove(input);
            return;
        }

        switch (input)
        {
            case InputKey { Key: ConsoleKey.Enter or ConsoleKey.RightArrow } when SelectedLocked:
                break;
            case InputKey { Key: ConsoleKey.Tab }:
                _filter = NextGroup(_filter);
                Search(_query);
                break;
            case InputKey { Key: ConsoleKey.RightArrow } when _matches.Count > 0:
                _moving = true;
                _destination = _matches[_selected].Group switch
                {
                    ResumeGroup.Interactive => ResumeGroup.Automation,
                    ResumeGroup.Automation => ResumeGroup.Interactive,
                    _ => null
                };
                break;
            case InputKey { Key: ConsoleKey.Escape }:
                Closed = true;
                break;
            case InputKey { Key: ConsoleKey.Enter } when _matches.Count > 0:
                ChosenId = _matches[_selected].Id;
                Closed = true;
                break;
            case InputKey { Key: ConsoleKey.UpArrow }:
                MoveSelection(-1);
                break;
            case InputKey { Key: ConsoleKey.DownArrow }:
                MoveSelection(1);
                break;
            case InputKey { Key: ConsoleKey.PageUp }:
                MoveSelection(-_visible);
                break;
            case InputKey { Key: ConsoleKey.PageDown }:
                MoveSelection(_visible);
                break;
            case InputWheel wheel:
                Scroll(-wheel.Delta);
                break;
            case InputKey { Key: ConsoleKey.Backspace } when _query.Length > 0:
                Search(_query[..TextWidth.MoveLeft(_query, _query.Length)]);
                break;
            case InputPaste paste:
                Search(_query + TerminalText.SanitizeLine(paste.Text));
                break;
            case InputKey key when !char.IsControl(key.KeyChar):
                Search(_query + key.KeyChar);
                break;
            default:
                break;
        }
    }

    public IReadOnlyList<PaintLine> Paint(int width, int height)
    {
        var frame = new PaintLine[height];
        Array.Fill(frame, PaintLine.Blank);
        _grouped = height >= 12;
        _today = DateTime.Today;
        _spacious = _grouped && Density == "spacious";
        _gap = _grouped && Density != "compact" ? 1 : 0;
        _listRows = Math.Max(0, height - HeaderRows - (_grouped ? 2 : 1));
        RevealSelection();

        const string title = "Resume Session";
        var count = _matches.Count == 1 ? "1 session" : $"{_matches.Count} sessions";
        Write(frame, 0, Theme.Accent, width >= 40 ? title + count.PadLeft(width - title.Length) : title, width);
        if (_grouped)
        {
            var rule = PaintLine.Colored(Theme.Rule, new string('─', width));
            frame[3] = rule;
            frame[^2] = rule;
        }
        if (height > 1)
        {
            frame[1] = FilterTabs(width);
        }

        Write(frame, 2, Theme.Semantic("focused", Theme.Accent), "Search > " + TerminalText.SanitizeLine(_query), width);
        if (_moving)
        {
            var target = _destination?.ToString() ?? $"Default ({_matches[_selected].DefaultGroup})";
            Write(frame, 3, Theme.Accent, $"Move to: {target}", width);
        }
        else if (_notice is not null)
        {
            Write(frame, 3, Theme.Accent, TerminalText.SanitizeLine(_notice), width);
        }

        if (SelectedLocked)
        {
            Write(frame, height - 1, Theme.Warning, "Session in use. Resume and move unavailable.  Esc cancel", width);
        }
        else
        {
            Write(frame, height - 1, Theme.Muted, _moving
                ? "Tab change destination  Enter confirm  Esc back"
                : "Tab filter  Right move  Up/Down select  Enter resume  Esc cancel", width);
        }

        if (_matches.Count == 0)
        {
            VisibleProbeIds = [];
            if (_listRows > 0)
            {
                Write(frame, HeaderRows, Theme.Muted, "No matching sessions", width);
            }

            return frame;
        }

        var entries = FitCount(_first, 1);
        VisibleProbeIds = _matches.Skip(_first).Take(entries).Select(item => item.Id)
            .Where(id => id != currentId).ToArray();
        var rows = new PaintLine[_listRows];
        Array.Fill(rows, PaintLine.Blank);
        var barred = _matches.Count > entries;
        var bodyWidth = barred ? Math.Max(1, width - TranscriptScrollbar.Columns) : width;
        var cursor = 0;
        for (var index = _first; index < _first + entries; index++)
        {
            var session = _matches[index];
            var selected = index == _selected;
            if (index > _first)
            {
                cursor += _gap;
            }
            if (_grouped && (index == _first || Bucket(index) != Bucket(index - 1)))
            {
                Write(rows, cursor++, Theme.Accent, Bucket(index), bodyWidth);
            }
            rows[cursor++] = EntryLabel(session, selected, bodyWidth);
            if (_spacious)
            {
                Write(rows, cursor++, Theme.Muted, Indent + Workspace(session), bodyWidth);
            }
            rows[cursor++] = Metadata(session, bodyWidth);
        }

        IReadOnlyList<PaintLine> body = rows;
        if (barred && entries > 0)
        {
            // Scale session counts to viewport rows without scanning off-screen dates.
            var total = (int)Math.Ceiling((double)_listRows * _matches.Count / entries);
            var back = (int)Math.Round((double)(total - _listRows) * (_matches.Count - _first - entries) / (_matches.Count - entries));
            body = TranscriptScrollbar.Apply(rows, width, total, back);
        }

        for (var row = 0; row < body.Count; row++)
        {
            frame[HeaderRows + row] = body[row];
        }

        return frame;
    }

    private PaintLine Metadata(ResumeOption session, int width)
    {
        var current = session.Id == currentId;
        var status = current ? "[Current]" : _locked.Contains(session.Id) ? "[Locked]" : null;
        var prefix = status is null
            ? new PaintLine(Indent, Indent).Fit(width)
            : PaintLine.Colored($"bold {(current ? Theme.Ok : Theme.Warning)}",
                TextWidth.Truncate($"{Indent}{status} ", width));

        var time = session.UpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Unknown time";
        var id = session.Id[..Math.Min(8, session.Id.Length)];
        var turns = session.UserTurns == 1 ? "1 turn" : $"{session.UserTurns} turns";
        var details = _grouped
            ? $"{time}  ·  {turns}  ·  {id}  ·  {session.Group}"
            : $"{id}{Indent}{time}{Indent}{turns}{Indent}{session.Group}";
        var tail = PaintLine.Colored(Theme.Muted,
            TextWidth.Truncate(TerminalText.SanitizeLine(details), width - prefix.Plain.Length));
        return new PaintLine(prefix.Markup + tail.Markup, prefix.Plain + tail.Plain);
    }

    private PaintLine FilterTabs(int width)
    {
        var automation = _options.Count(item => item.Group == ResumeGroup.Automation);
        var archivedCount = _options.Count(item => item.Group == ResumeGroup.Archived);
        var hint = PaintLine.Colored(Theme.Muted, "Tab: ");
        var interactive = Tab(ResumeGroup.Interactive, _options.Count - automation - archivedCount);
        var automated = Tab(ResumeGroup.Automation, automation);
        var archived = Tab(ResumeGroup.Archived, archivedCount);
        var all = Tab(null, _options.Count);
        var line = new PaintLine(
            $"{hint.Markup}{interactive.Markup} {automated.Markup} {archived.Markup} {all.Markup}",
            $"{hint.Plain}{interactive.Plain} {automated.Plain} {archived.Plain} {all.Plain}");
        if (TextWidth.Measure(line.Plain) <= width)
        {
            return line;
        }

        var active = _filter switch
        {
            ResumeGroup.Interactive => interactive,
            ResumeGroup.Automation => automated,
            ResumeGroup.Archived => archived,
            _ => all
        };
        var selected = PaintLine.Colored(Theme.Selected,
            TextWidth.Truncate(active.Plain, Math.Max(0, width - hint.Plain.Length)));
        return new PaintLine(hint.Markup + selected.Markup, hint.Plain + selected.Plain).Fit(width);

        PaintLine Tab(ResumeGroup? group, int count)
        {
            var label = $"{group?.ToString() ?? "All"} {count}";
            return group == _filter
                ? PaintLine.Colored(Theme.Selected, $"[{label}]")
                : PaintLine.Colored(Theme.Muted, $" {label} ");
        }
    }

    private static ResumeGroup? NextGroup(ResumeGroup? group) => group switch
    {
        ResumeGroup.Interactive => ResumeGroup.Automation,
        ResumeGroup.Automation => ResumeGroup.Archived,
        ResumeGroup.Archived => null,
        _ => ResumeGroup.Interactive
    };

    private void HandleMove(IInputEvent input)
    {
        switch (input)
        {
            case InputKey { Key: ConsoleKey.Tab }:
                _destination = NextGroup(_destination);
                break;
            case InputKey { Key: ConsoleKey.Enter }:
                PendingMove = (_matches[_selected].Id, _destination);
                break;
            case InputKey { Key: ConsoleKey.Escape }:
                _moving = false;
                break;
        }
    }

    public void CompleteMove(string? error)
    {
        if (PendingMove is not { } request)
        {
            return;
        }

        PendingMove = null;
        _moving = false;
        if (error is not null)
        {
            _notice = error;
            return;
        }

        var item = _matches[_selected];
        var group = request.Destination ?? item.DefaultGroup;
        _options[_options.IndexOf(item)] = item with { Group = group };
        var index = _selected;
        Search(_query);
        _selected = Math.Min(index, Math.Max(0, _matches.Count - 1));
        _notice = $"Moved to {group}.";
    }

    private void Search(string query)
    {
        _query = query;
        _matches = _options.Where(session => (_filter is null || session.Group == _filter)
            && (query.Length == 0 || Matches(session, query))).ToArray();
        _selected = 0;
        _first = 0;
    }

    private static bool Matches(ResumeOption session, string query) =>
        session.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || session.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
        || session.Preview.Contains(query, StringComparison.OrdinalIgnoreCase)
        || session.Workspace.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrWhiteSpace(session.Workspace)
            && PathDisplay.Shorten(session.Workspace).Contains(query, StringComparison.OrdinalIgnoreCase));

    private void MoveSelection(int delta)
    {
        _selected = Math.Clamp(_selected + delta, 0, Math.Max(0, _matches.Count - 1));
        RevealSelection();
    }

    private string Bucket(int index)
    {
        if (_matches[index].UpdatedUtc is not { } updated)
        {
            return "Older";
        }
        var day = updated.LocalDateTime.Date;
        var age = (_today - day).Days;
        if (age <= 0)
        {
            return "Today";
        }
        if (age == 1)
        {
            return "Yesterday";
        }
        return age <= ((int)_today.DayOfWeek + 6) % 7 ? "Earlier this week" : "Older";
    }

    // Count whole sessions in either direction, including the heading at the viewport edge.
    private int FitCount(int start, int direction)
    {
        var remaining = _listRows;
        var count = 0;
        for (var i = start; i >= 0 && i < _matches.Count; i += direction)
        {
            remaining -= EntryRows + (count == 0 ? 0 : _gap);
            if (_grouped && (count == 0 || Bucket(i) != Bucket(i - direction)))
            {
                remaining--;
            }
            if (remaining < 0)
            {
                break;
            }
            count++;
        }
        return count;
    }

    private int LastStart => Math.Max(0, _matches.Count - Math.Max(1, FitCount(_matches.Count - 1, -1)));

    private void RevealSelection()
    {
        _first = Math.Min(_first, Math.Min(_selected, LastStart));
        _visible = Math.Max(1, FitCount(_first, 1));
        if (_selected >= _first + _visible)
        {
            _first = _selected - Math.Max(1, FitCount(_selected, -1)) + 1;
            _visible = Math.Max(1, FitCount(_first, 1));
        }
    }

    private void Scroll(int delta)
    {
        _first = Math.Clamp(_first + delta, 0, LastStart);
        _visible = Math.Max(1, FitCount(_first, 1));
        _selected = Math.Clamp(_selected, _first, _first + _visible - 1);
    }

    private static string Workspace(ResumeOption session) =>
        string.IsNullOrWhiteSpace(session.Workspace) ? "" : TerminalText.SanitizeLine(PathDisplay.Shorten(session.Workspace));

    private PaintLine EntryLabel(ResumeOption session, bool selected, int width)
    {
        var marker = selected ? "> " : Indent;
        var title = TerminalText.SanitizeLine(session.Title);
        var path = listWorkspace && !_spacious ? TextWidth.Truncate(Workspace(session), width / 3) : "";
        var suffix = path.Length == 0 ? PaintLine.Blank : PaintLine.Colored(Theme.Muted, Indent + path);
        var label = PaintLine.Colored(selected ? Theme.Selected : Theme.User,
            TextWidth.Truncate(marker + title, width - TextWidth.Measure(suffix.Plain)));
        return new PaintLine(label.Markup + suffix.Markup, label.Plain + suffix.Plain).Fit(width);
    }

    private static void Write(PaintLine[] frame, int row, string color, string text, int width)
    {
        if (row >= 0 && row < frame.Length)
        {
            frame[row] = PaintLine.Colored(color, TextWidth.Truncate(TerminalText.SanitizeLine(text), width));
        }
    }
}
