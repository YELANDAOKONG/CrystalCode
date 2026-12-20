using CrystalCode.Display.Cards;
using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    private TranscriptPreferences? _preferences;
    private int _sidebarPage;
    private SidebarTabs? _paintedTabs;
    private SidebarTabs Tabs => new(_childSessions.Count > 0, _pursue is not null);

    private TranscriptLayout VisibleLayout(TranscriptLayout layout) =>
        Tabs.Active(layout.SidebarSession, layout.SidebarDetail) is "Todos" or "Session"
            ? layout with { SidebarDetail = null } : layout;
    private int _menuRow = -1;
    private bool _visibilityMenu;
    private SessionSidebarMenu? _sidebarMenu;
    private int _sidebarGroupRow;
    private bool _browsing;
    private (int Index, string Role)? _focus;
    private ShellRegions _paintedRegions;
    private int _viewRows;
    private int _viewWidth;
    private int _viewStart;

    private PaintLine TranscriptStatus(int width)
    {
        if (_copyNotice is not null && Environment.TickCount64 >= _copyNoticeUntil)
        {
            _copyNotice = null;
        }
        if (_copyNotice is not null)
        {
            return PaintLine.Colored(Theme.Selected, "  " + _copyNotice).Fit(width);
        }
        if (_range is not null)
        {
            var action = _range.Marking ? "Marking" : "Range";
            return PaintLine.Colored(Theme.Selected,
                $"  {action} · Enter/click highlight: copy · Esc: cancel · Shift/Space: extend · Up/Down at edges: message").Fit(width);
        }
        if (_selectedMessage is not null)
        {
            var role = _selectedMessage.Kind == TranscriptKind.User ? "You" : "Assistant";
            return PaintLine.Colored(Theme.Selected,
                $"  {role} · Up/Down: select · Enter or click selection: copy Markdown · Esc: exit").Fit(width);
        }
        return _browsing
            ? PaintLine.Colored(Theme.Selected, "  Browse · Up/Down: select · Enter: toggle · C: copy · Esc: return").Fit(width)
            : _chrome.StatusLine(width);
    }

    internal void LoadLayout(string root)
    {
        _preferences = new TranscriptPreferences(root);
        _log.Configure(_preferences.Load());
    }

    private void HandleSettingsMenu(IInputEvent item, ConsoleKey key, TranscriptLayout layout)
    {
        var page = _statusMenu.Page ?? (_visibilityMenu ? VisibilityPage : _sidebarMenu?.Page ?? LayoutMenu.Page);
        if (_statusMenu.Page is not null && item is InputWheel wheel)
        {
            _menuRow = Math.Clamp(_menuRow - wheel.Delta, 0, page.Count - 1);
        }
        else if (key == ConsoleKey.Escape)
        {
            CloseSettingsPage();
        }
        else if (key is ConsoleKey.UpArrow or ConsoleKey.DownArrow)
        {
            _menuRow = (_menuRow + (key == ConsoleKey.UpArrow ? -1 : 1) + page.Count) % page.Count;
        }
        else if (key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.Enter or ConsoleKey.Spacebar
            || item is InputClick)
        {
            if (item is InputClick click)
            {
                var index = page.HitTest(click.Row, _paintedHeight);
                if (index < 0)
                {
                    return;
                }
                _menuRow = index;
            }
            if (_statusMenu.Page is not null)
            {
                _menuRow = _statusMenu.Change(_menuRow, key);
                return;
            }
            if (_visibilityMenu)
            {
                ChangeVisibility(key);
                return;
            }
            if (_sidebarMenu is not null)
            {
                HandleSidebarMenu(item, key, layout);
                return;
            }
            if (_menuRow == LayoutMenu.StatusLineRow)
            {
                _statusMenu.Open();
                _menuRow = 0;
                return;
            }
            if (_menuRow == LayoutMenu.SessionRow)
            {
                _sidebarMenu = new();
                _menuRow = 0;
                return;
            }
            var updated = TranscriptPreferences.Change(layout, _menuRow, key == ConsoleKey.LeftArrow ? -1 : 1, Tabs);
            ApplyLayout(updated);
        }
    }

    private void CloseSettingsPage()
    {
        if (_statusMenu.Page is not null)
        {
            _menuRow = _statusMenu.Back();
            return;
        }
        if (_sidebarMenu is { IsSubmenu: true })
        {
            _sidebarMenu = new();
            _menuRow = _sidebarGroupRow;
            return;
        }
        _menuRow = _sidebarMenu is null ? -1 : LayoutMenu.SessionRow;
        _sidebarMenu = null;
    }

    private void HandleSidebarMenu(IInputEvent item, ConsoleKey key, TranscriptLayout layout)
    {
        var menu = _sidebarMenu!;
        if (_menuRow == menu.Page.Count - 1)
        {
            CloseSettingsPage();
            return;
        }
        var options = layout.SessionSidebar ?? SessionSidebarOptions.Default;
        if (menu.Ordering)
        {
            HandleGroupOrder(layout, options, menu, key);
            return;
        }
        if (!menu.IsSubmenu && _menuRow == SessionSidebarMenu.OrderRow)
        {
            _sidebarGroupRow = _menuRow;
            _sidebarMenu = new(ordering: true);
            _menuRow = 0;
            return;
        }
        if (!menu.IsSubmenu && _menuRow >= SessionSidebarMenu.FirstGroup
            && (key is ConsoleKey.Enter or ConsoleKey.RightArrow || item is InputClick))
        {
            _sidebarGroupRow = _menuRow;
            _sidebarMenu = new(options.Ordered(SessionSidebarOptions.Groups).ElementAt(_menuRow - SessionSidebarMenu.FirstGroup));
            _menuRow = 0;
            return;
        }
        ApplyLayout(layout with { SessionSidebar = menu.Change(options, _menuRow, key == ConsoleKey.LeftArrow ? -1 : 1) });
    }

    private void HandleGroupOrder(TranscriptLayout layout, SessionSidebarOptions options, SessionSidebarMenu menu, ConsoleKey key)
    {
        var count = SessionSidebarOptions.Groups.Length;
        if (_menuRow == count)
        {
            if (key is not (ConsoleKey.LeftArrow or ConsoleKey.RightArrow))
            {
                menu.Moving = null;
                ApplyLayout(layout with { SessionSidebar = options with { GroupOrder = null } });
            }
            return;
        }

        var from = menu.Moving ?? _menuRow;
        if (key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow)
        {
            _menuRow = Math.Clamp(from + (key == ConsoleKey.LeftArrow ? -1 : 1), 0, count - 1);
        }
        else if (menu.Moving is null)
        {
            menu.Moving = _menuRow;
            return;
        }
        menu.Moving = null;
        if (from != _menuRow)
        {
            ApplyLayout(layout with { SessionSidebar = options.MoveGroup(from, _menuRow) });
        }
    }

    private void ApplyLayout(TranscriptLayout layout, bool resetPage = true)
    {
        if (resetPage)
        {
            _sidebarPage = 0;
        }
        if (_log.Layout?.BashPreview != layout.BashPreview)
        {
            _bashExpanded = null;
            _bashIndex = 0;
            _nextBashRead = 0;
        }
        _log.Configure(layout);
        _preferences?.Save(layout);
    }

    private bool HandleTranscript(IInputEvent item)
    {
        if (item is not InputPointer)
        {
            _copyNotice = null;
        }
        if (HandleCopyInput(item))
        {
            return true;
        }
        if (_preferences is null || _log.Layout is not { } layout)
        {
            return false;
        }
        var key = item is InputKey { Modifiers: ConsoleModifiers.None } input ? input.Key : default;
        if (key == ConsoleKey.F2 && _menuRow < 0 && _picker is null && !ChildViewActive)
        {
            CycleBash();
            return true;
        }
        if (key is ConsoleKey.F3 or ConsoleKey.F4)
        {
            var visibility = key == ConsoleKey.F3;
            _menuRow = _menuRow >= 0 && visibility == _visibilityMenu ? -1 : 0;
            _statusMenu.Close();
            _sidebarMenu = null;
            _visibilityMenu = visibility;
            _visibilityError = null;
            return true;
        }
        if (_menuRow >= 0)
        {
            HandleSettingsMenu(item, key, VisibleLayout(layout));
            return true;
        }
        if (layout.TodoSidebar
            && item is InputKey { Key: ConsoleKey.F12, Modifiers: ConsoleModifiers.Shift })
        {
            _sidebarPage++;
            return true;
        }
        if (key is ConsoleKey.F10 or ConsoleKey.F12)
        {
            ApplyLayout(key == ConsoleKey.F10
                ? layout with { TodoSidebar = !layout.TodoSidebar }
                : TranscriptPreferences.CycleSidebar(layout, Tabs, 1, includeOff: false));
            return true;
        }
        if (layout.TodoSidebar && item is InputClick tab && _paintedTabs is { } tabs && _viewWidth > 0)
        {
            var column = tab.Column - _viewWidth - TranscriptScrollbar.Columns;
            if (column >= 0 && tab.Row < _viewRows)
            {
                if (column >= 4 && column < _paintedRegions.SidebarWidth - 1
                    && tabs.SectionRows.TryGetValue(tab.Row, out var title)
                    && layout.SessionSidebar is { Folding: true } options)
                {
                    ApplyLayout(layout with { SessionSidebar = options.ToggleFold(title) }, resetPage: false);
                    return true;
                }
                var target = tab.Row == 0 ? tabs.Hit(_paintedRegions.SidebarWidth, column) : null;
                if (tabs.HitPage(tab.Row, column) || target == tabs.Active(layout.SidebarSession, layout.SidebarDetail))
                {
                    _sidebarPage++;
                }
                else if (target is not null)
                {
                    ApplyLayout(TranscriptPreferences.SelectSidebar(layout, target));
                }
                return true;
            }
        }
        if (key == ConsoleKey.F5 || _browsing && key == ConsoleKey.Escape)
        {
            _browsing = !_browsing;
            _focus = null;
            if (!_browsing)
            {
                return true;
            }
        }
        if (_viewWidth == 0 || _viewRows == 0)
        {
            return _browsing;
        }
        if (item is InputWheel || key is ConsoleKey.PageUp or ConsoleKey.PageDown || !_browsing && item is not InputClick)
        {
            return false;
        }
        var total = _log.RowCount(_viewWidth);
        var targets = _log.Targets;
        var selected = targets.FirstOrDefault(t => t.Key == _focus);
        if (item is InputClick mouse)
        {
            if (mouse.Row >= _viewRows)
            {
                if (!ChildViewActive && mouse.Row >= _paintedRegions.ComposerTop)
                {
                    _composer.Click(mouse.Row - _paintedRegions.ComposerTop, mouse.Column);
                }
                else if (_picker is not null && mouse.Row >= _paintedRegions.OverlayTop
                    && mouse.Row < _paintedRegions.OverlayTop + _paintedRegions.OverlayRows)
                {
                    var index = _picker.WindowStart + _overlayScroll + mouse.Row - _paintedRegions.OverlayTop;
                    if ((uint)index < (uint)_picker.Matches.Count)
                    {
                        _composer.ReplaceText(_picker.Move(index - _picker.Selected).CompletedText);
                        ComposerEdited();
                    }
                }
                _browsing = false;
                _focus = null;
                return true;
            }
            if (mouse.Column == _viewWidth + TranscriptScrollbar.Columns - 1)
            {
                _scrollAnchor.Reset();
                var fraction = (double)(_viewRows - 1 - mouse.Row) / Math.Max(1, _viewRows - 1);
                _scrollBack = (int)Math.Round(Math.Max(0, total - _viewRows) * fraction);
                return true;
            }
            if (mouse.Column >= _viewWidth)
            {
                return true;
            }
            var row = mouse.Row + _viewStart;
            selected = targets.FirstOrDefault(t => t.Contains(row, mouse.Column));
        }
        else
        {
            var current = selected?.Row ?? _viewStart + _viewRows;
            selected = key switch
            {
                ConsoleKey.UpArrow => targets.LastOrDefault(t => t.Row < current) ?? selected,
                ConsoleKey.DownArrow => targets.FirstOrDefault(t => t.Row > current) ?? selected,
                ConsoleKey.Home => targets.FirstOrDefault(),
                ConsoleKey.End => targets.LastOrDefault(),
                _ => selected ?? targets.LastOrDefault(t => t.Row < current) ?? targets.FirstOrDefault()
            };
        }
        if (selected is null)
        {
            return true;
        }
        _focus = _browsing ? selected.Key : null;
        var position = Math.Clamp(selected.Row - _viewStart, 0, Math.Max(0, _viewRows - selected.Height));
        if (item is InputClick || key is ConsoleKey.Enter or ConsoleKey.Spacebar
            || key == ConsoleKey.LeftArrow && selected.Open || key == ConsoleKey.RightArrow && !selected.Open)
        {
            var previousTotal = total;
            _log.Toggle(selected);
            total = _log.RowCount(_viewWidth);
            // Reveal the whole disclosure when it fits, including results below the call.
            // A message preview already contains body rows before it opens.
            var height = selected.Open
                ? _log.Targets.First(t => t.Key == selected.Key).Height
                : selected.Height + selected.PreviewRows + total - previousTotal;
            position = Math.Min(position, Math.Max(0, _viewRows - height));
        }
        _scrollAnchor.Reset();
        _scrollBack = _log.ClampScroll(_viewWidth, _viewRows, total - _viewRows - selected.Row + position);
        _viewStart = total - _viewRows - _scrollBack;
        return true;
    }

    internal IReadOnlyList<PaintLine> TranscriptRows(int width, int rows)
    {
        if (_viewWidth != 0 && width != _viewWidth || rows <= 0)
        {
            ClearRange();
        }
        _viewWidth = width;
        _viewRows = rows;
        _viewStart = _log.RowCount(width) - rows - _scrollBack;
        var lines = _log.Viewport(width, rows, _scrollBack).ToArray();
        if (_range is { } selection)
        {
            var target = selection.Target;
            if (selection.Width == width && _log.Messages(width).Any(m => ReferenceEquals(m.Entry, target.Entry)
                && m.Row == target.Row && m.Height == target.Height))
            {
                selection.Highlight(lines, target.Row - _viewStart);
            }
            else
            {
                ClearRange();
            }
        }
        else if (_selectedMessage is not null)
        {
            HighlightMessage(lines);
        }
        else if (_browsing && _log.Targets.FirstOrDefault(t => t.Key == _focus) is { } selected)
        {
            var index = selected.Row - _viewStart;
            if ((uint)index < (uint)lines.Length)
            {
                lines[index] = lines[index].WithGutterMarker(selected.Indent, "›", Theme.Selected);
            }
        }
        return lines;
    }
}
