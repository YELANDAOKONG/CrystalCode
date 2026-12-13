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
    private const int EntryRows = 2;
    private const int FooterRows = 1;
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
        var listRows = height - HeaderRows - FooterRows;
        _visible = Math.Max(1, listRows / EntryRows);
        RevealSelection();

        Write(frame, 0, Theme.Accent, "Resume Session", width);
        if (height > 1)
        {
            frame[1] = FilterTabs(width);
        }

        Write(frame, 2, Theme.Accent, "Search > " + TerminalText.SanitizeLine(_query), width);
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
            if (listRows > 0)
            {
                Write(frame, HeaderRows, Theme.Muted, "No matching sessions", width);
            }

            return frame;
        }

        var entries = Math.Min(Math.Max(0, listRows / EntryRows), _matches.Count - _first);
        VisibleProbeIds = _matches.Skip(_first).Take(entries).Select(item => item.Id)
            .Where(id => id != currentId).ToArray();
        var rows = new PaintLine[entries * EntryRows];
        var barred = _matches.Count > _visible;
        var bodyWidth = barred ? Math.Max(1, width - TranscriptScrollbar.Columns) : width;
        for (var index = 0; index < entries; index++)
        {
            var session = _matches[_first + index];
            var selected = _first + index == _selected;
            var label = EntryLabel(session, selected, bodyWidth);
            Write(rows, index * EntryRows, selected ? Theme.Selected : Theme.User, label, bodyWidth);
            rows[index * EntryRows + 1] = Metadata(session, bodyWidth);
        }

        IReadOnlyList<PaintLine> body = rows;
        if (barred)
        {
            var rowsBelow = (_matches.Count - _first - entries) * EntryRows;
            body = TranscriptScrollbar.Apply(rows, width, _matches.Count * EntryRows, rowsBelow);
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
                TextWidth.Truncate($"{Indent}{status}{Indent}", width));

        var time = session.UpdatedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Unknown time";
        var details = $"{session.Id}{Indent}{time}{Indent}{session.UserTurns} turns{Indent}{session.Group}";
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

    private void RevealSelection()
    {
        _first = Math.Clamp(_first, 0, Math.Max(0, _matches.Count - _visible));
        _first = Math.Clamp(_first, Math.Max(0, _selected - _visible + 1), _selected);
    }

    private void Scroll(int delta)
    {
        _first = Math.Clamp(_first + delta, 0, Math.Max(0, _matches.Count - _visible));
        _selected = Math.Clamp(_selected, _first, _first + _visible - 1);
    }

    private string EntryLabel(ResumeOption session, bool selected, int width)
    {
        var marker = selected ? "> " : Indent;
        var title = TerminalText.SanitizeLine(session.Title);
        if (!listWorkspace || string.IsNullOrWhiteSpace(session.Workspace))
        {
            return marker + title;
        }

        var path = TerminalText.SanitizeLine(PathDisplay.Shorten(session.Workspace));
        path = TextWidth.Truncate(path, width / 3);
        var titleWidth = width - TextWidth.Measure(marker + Indent + path);
        return marker + TextWidth.Truncate(title, titleWidth) + Indent + path;
    }

    private static void Write(PaintLine[] frame, int row, string color, string text, int width)
    {
        if (row >= 0 && row < frame.Length)
        {
            frame[row] = PaintLine.Colored(color, TextWidth.Truncate(TerminalText.SanitizeLine(text), width));
        }
    }
}
