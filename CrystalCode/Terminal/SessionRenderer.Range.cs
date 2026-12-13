using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    private MessageSelection? _range;
    private (MessageTarget Message, int Column, int Row)? _press;
    private InputPointer? _drag;
    private const int DragScrollMilliseconds = 65;
    private long _nextDragScroll;

    private void ClearRange()
    {
        _range = null;
        _press = null;
        _drag = null;
    }

    private void BeginRange(int direction = 0)
    {
        var width = _viewWidth > 0 ? _viewWidth : ShellLayout.MinUsableWidth;
        var messages = _log.Messages(width);
        var row = _range?.Target.Row ?? _viewStart + _viewRows;
        var target = direction > 0 ? messages.FirstOrDefault(m => m.Row > row)
            : messages.LastOrDefault(m => m.Row < row) ?? (direction == 0 ? messages.LastOrDefault() : null);
        if (target is null || new MessageSelection(target, width) is not { Empty: false } selection)
        {
            CopyNotice("No selectable text.");
            return;
        }
        ClearRange();
        _range = selection;
        RevealRange(selection);
    }

    private void RevealRange(MessageSelection selection)
    {
        if (_viewRows > 0)
        {
            SetRangeTop(Math.Clamp(_viewStart, selection.Row - _viewRows + 1, selection.Row));
        }
    }

    private void SetRangeTop(int top)
    {
        _scrollAnchor.Reset();
        var bottom = _log.RowCount(_viewWidth) - _viewRows;
        _scrollBack = _log.ClampScroll(_viewWidth, _viewRows, bottom - top);
        _viewStart = bottom - _scrollBack;
    }

    internal bool ScrollDrag(long now)
    {
        if (_drag is not { } drag || _range is not { } selection || _composerPaused
            || _modalOverlay.Count > 0 || now < _nextDragScroll)
        {
            return false;
        }
        var target = selection.Target;
        var top = _viewStart;
        if (drag.Row <= 0 && top > target.Row)
        {
            SetRangeTop(top - 1);
        }
        else if (drag.Row >= _viewRows - 1 && top + _viewRows < target.Row + target.Height)
        {
            SetRangeTop(top + 1);
        }
        if (top == _viewStart)
        {
            return false;
        }
        UpdateDrag(drag);
        _nextDragScroll = now + DragScrollMilliseconds;
        return true;
    }

    private int DragEdge(int row) => row <= 0 ? -1 : row >= _viewRows - 1 ? 1 : 0;

    private void UpdateDrag(InputPointer pointer)
    {
        if (_press is not { } press)
        {
            return;
        }
        var target = press.Message;
        var row = Math.Clamp(pointer.Row, 0, _viewRows - 1) + _viewStart - target.Row;
        if (_range is not null && _drag is null)
        {
            if (pointer.Released)
            {
                _press = null;
                if (row == press.Row && pointer.Column == press.Column)
                {
                    ConfirmRange();
                }
                return;
            }
            if (row == press.Row && pointer.Column == press.Column)
            {
                return;
            }
        }
        if (_range is null && !pointer.Released && (row != press.Row || pointer.Column != press.Column))
        {
            var selection = new MessageSelection(target, _viewWidth);
            if (!selection.Empty)
            {
                _range = selection;
            }
        }
        if (_range is { } range)
        {
            range.Drag(range.Hit(press.Row, press.Column), range.Hit(row, pointer.Column));
            if (_drag is null || DragEdge(_drag.Row) != DragEdge(pointer.Row))
            {
                _nextDragScroll = Environment.TickCount64 + DragScrollMilliseconds;
            }
            _drag = pointer;
        }
        if (pointer.Released)
        {
            _press = null;
            _drag = null;
        }
    }

    private void ConfirmRange()
    {
        _pendingCopy = _range!.Copy();
        ClearRange();
    }

    private bool HandleRangeInput(IInputEvent item)
    {
        if (item is InputClick click)
        {
            if (_range is { } selection && click.Row < _viewRows
                && selection.Contains(_viewStart + click.Row - selection.Target.Row, click.Column))
            {
                _press = (selection.Target, click.Column, _viewStart + click.Row - selection.Target.Row);
                _drag = null;
                return true;
            }
            ClearRange();
            if (_viewWidth > 0 && click.Row < _viewRows && click.Column < _viewWidth)
            {
                var row = _viewStart + click.Row;
                var target = _log.Messages(_viewWidth).FirstOrDefault(m => m.Contains(row));
                if (target is not null && !_log.Targets.Any(t => t.Contains(row, click.Column))
                    && (target.Entry.Kind != TranscriptKind.User || row > target.Row && row < target.Row + target.Height - 1))
                {
                    _press = (target, click.Column, row - target.Row);
                    return true;
                }
            }
            return false;
        }
        if (item is InputPointer { Right: false } pointer)
        {
            UpdateDrag(pointer);
            return true;
        }
        if (item is InputPointer)
        {
            return true;
        }
        _press = null;
        _drag = null;
        if (_range is null)
        {
            return false;
        }
        if (item is InputWheel)
        {
            return false;
        }
        if (item is InputKey { Key: ConsoleKey.Enter })
        {
            ConfirmRange();
            return true;
        }
        if (item is InputKey key)
        {
            if (key.Modifiers == ConsoleModifiers.None && !_range.Marking && _range.AtEdge(key.Key))
            {
                BeginRange(key.Key == ConsoleKey.UpArrow ? -1 : 1);
                return true;
            }
            switch (key.Key)
            {
                case ConsoleKey.Escape:
                    ClearRange();
                    break;
                case ConsoleKey.Spacebar:
                case default(ConsoleKey) when key.KeyChar == ' ':
                    _range.Marking = !_range.Marking;
                    break;
                case ConsoleKey.A when key.Modifiers.HasFlag(ConsoleModifiers.Control):
                    _range.SelectAll();
                    break;
                case ConsoleKey.PageUp:
                case ConsoleKey.PageDown:
                    BeginRange(key.Key == ConsoleKey.PageUp ? -1 : 1);
                    break;
                default:
                    _range.Move(key.Key, key.Modifiers.HasFlag(ConsoleModifiers.Shift));
                    RevealRange(_range);
                    break;
            }
        }
        return true;
    }
}
