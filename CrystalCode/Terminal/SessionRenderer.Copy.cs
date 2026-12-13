using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    private const int CopyNoticeMilliseconds = 3000;
    private TranscriptEntry? _selectedMessage;
    private string? _pendingCopy;
    private string? _copyNotice;
    private long _copyNoticeUntil;
    internal Func<string, CancellationToken, Task<bool>> CopyTextAsync { get; set; } = ClipboardTextWriter.WriteAsync;

    private bool TryCopyCommand(string text)
    {
        var command = text.Trim();
        if (!command.Equals("/copy", StringComparison.OrdinalIgnoreCase)
            && !command.StartsWith("/copy ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var argument = command["/copy".Length..].Trim();
        var range = argument.Equals("range", StringComparison.OrdinalIgnoreCase);
        if (!range && argument.Length > 0 && !argument.Equals("select", StringComparison.OrdinalIgnoreCase))
        {
            CopyNotice("Use /copy, /copy select or /copy range.");
            return true;
        }
        _composer.ClearText();
        _picker = null;
        ComposerEdited();
        if (range)
        {
            BeginRange();
        }
        else if (argument.Length > 0)
        {
            SelectMessage(ConsoleKey.End);
        }
        else if (_log.LastAssistantMarkdown is { } reply)
        {
            _pendingCopy = reply;
        }
        else
        {
            CopyNotice("No assistant reply to copy.");
        }
        return true;
    }

    private void CopyNotice(string message)
    {
        _copyNotice = message;
        _copyNoticeUntil = Environment.TickCount64 + CopyNoticeMilliseconds;
    }

    private bool HandleCopyInput(IInputEvent item)
    {
        var key = item is InputKey { Modifiers: ConsoleModifiers.None } input ? input.Key : default;
        if (_selectedMessage is null)
        {
            if (_menuRow < 0 && HandleRangeInput(item))
            {
                return true;
            }
            if (_browsing && key == ConsoleKey.C)
            {
                SelectMessage(ConsoleKey.End);
                return true;
            }
            return false;
        }
        if (item is InputWheel || key is ConsoleKey.PageUp or ConsoleKey.PageDown)
        {
            return false;
        }
        if (item is InputClick click)
        {
            if (click.Row >= _viewRows)
            {
                _selectedMessage = null;
                return false;
            }
            if (ClickMessage(click))
            {
                return true;
            }
            _selectedMessage = null;
            return false;
        }
        switch (key)
        {
            case ConsoleKey.UpArrow:
            case ConsoleKey.DownArrow:
            case ConsoleKey.Home:
            case ConsoleKey.End:
                SelectMessage(key);
                break;
            case ConsoleKey.Enter:
            case ConsoleKey.C:
                ConfirmCopy();
                break;
            case ConsoleKey.Escape:
                _selectedMessage = null;
                break;
            default:
                break;
        }
        return true;
    }

    private bool ClickMessage(InputClick click)
    {
        if (_viewWidth == 0 || click.Column >= _viewWidth || click.Row >= _viewRows)
        {
            return false;
        }
        var row = _viewStart + click.Row;
        if (_log.Targets.Any(target => target.Contains(row, click.Column)))
        {
            return false;
        }
        var target = _log.Messages(_viewWidth).FirstOrDefault(message => message.Contains(row));
        if (target is null)
        {
            return false;
        }
        if (ReferenceEquals(target.Entry, _selectedMessage))
        {
            ConfirmCopy();
        }
        else
        {
            _selectedMessage = target.Entry;
        }
        return true;
    }

    private void ConfirmCopy()
    {
        _pendingCopy = _selectedMessage?.Markdown;
        _selectedMessage = null;
    }

    private void SelectMessage(ConsoleKey key)
    {
        var width = _viewWidth > 0 ? _viewWidth : ShellLayout.MinUsableWidth;
        var messages = _log.Messages(width);
        if (messages.Count == 0)
        {
            CopyNotice("No messages to copy.");
            return;
        }
        var current = messages.FirstOrDefault(message => ReferenceEquals(message.Entry, _selectedMessage));
        var target = key switch
        {
            ConsoleKey.Home => messages[0],
            ConsoleKey.UpArrow => messages.LastOrDefault(m => m.Row < (current?.Row ?? int.MaxValue)) ?? messages[0],
            ConsoleKey.DownArrow => messages.FirstOrDefault(m => m.Row > (current?.Row ?? -1)) ?? messages[^1],
            _ => messages[^1]
        };
        _selectedMessage = target.Entry;
        if (_viewRows > 0)
        {
            var top = Math.Clamp(_viewStart, target.Row + Math.Min(_viewRows, target.Height) - _viewRows, target.Row);
            _scrollAnchor.Reset();
            _scrollBack = _log.ClampScroll(width, _viewRows, _log.RowCount(width) - top - _viewRows);
            _viewStart = _log.RowCount(width) - _viewRows - _scrollBack;
        }
    }

    private void HighlightMessage(PaintLine[] lines)
    {
        var selected = _log.Messages(_viewWidth).FirstOrDefault(message => ReferenceEquals(message.Entry, _selectedMessage));
        if (selected is null)
        {
            _selectedMessage = null;
            return;
        }
        var start = selected.Row - _viewStart;
        for (var i = Math.Max(0, start); i < Math.Min(lines.Length, start + selected.Height); i++)
        {
            lines[i] = lines[i].WithGutterMarker(0, "▌", Theme.Selected);
        }
    }
}
