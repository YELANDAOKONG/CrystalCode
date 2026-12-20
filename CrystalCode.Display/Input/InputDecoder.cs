using System.Text;

using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Input;

/// <summary>
/// Turns a ReadKey burst into events. Unix parsed keys, macOS Option-as-Meta,
/// and Windows VT character streams share this path.
/// </summary>
public sealed class InputDecoder
{
    private const char EscapeChar = '\u001b';
    private const string PasteStart = "\u001b[200~";
    private const string PasteEnd = "\u001b[201~";
    private const int WheelButtonBit = 64;
    private const int HorizontalWheelBit = 2;
    private const int WheelDownBit = 1;
    private const int X10Offset = 32;
    private const int X10MotionBit = 32;
    private const int MouseModifiers = 4 | 8 | 16;
    private const int X10PayloadLength = 3;
    private const int X10SequenceLength = 6;
    private const char X10CoordMin = ' ';

    private readonly StringBuilder _held = new();
    private readonly StringBuilder _paste = new();
    private bool _pasteOpen;

    public bool IsPasteOpen => _pasteOpen;

    public void Reset()
    {
        _held.Clear();
        _paste.Clear();
        _pasteOpen = false;
    }

    public IReadOnlyList<IInputEvent> Push(IReadOnlyList<ConsoleKeyInfo> burst)
    {
        ArgumentNullException.ThrowIfNull(burst);
        if (burst.Count == 0 && _held.Length == 0 && !_pasteOpen)
        {
            return [];
        }

        var source = OmitDotNetX10(burst, out var leading);
        if (leading is not null)
        {
            leading.AddRange(Push(source));
            return leading;
        }

        if (!_pasteOpen && _held.Length == 0 && burst.Count >= 2)
        {
            var flat = InputChars.From(burst);
            // The ESC of a mouse, mode, or cursor report can be consumed on
            // its own. The printable tail is ASCII and must not be pasted
            // into the composer.
            if (IsOrphanReport(flat))
            {
                return [];
            }

            if (flat.Length >= 2
                && burst.All(static key => key.KeyChar != '\0')
                && !flat.Contains(EscapeChar, StringComparison.Ordinal)
                && !burst.Any(static key => key.KeyChar == '\u0016'
                    || key.Key == ConsoleKey.V && key.Modifiers.HasFlag(ConsoleModifiers.Control))
                && HasPrintable(flat)
                && !IsOnlyEdits(burst)
                && !IsComposerBurst(burst, flat))
            {
                return [new InputPaste(NormalizePaste(flat))];
            }
        }

        if (!_pasteOpen && _held.Length == 0 && TryParsedKeys(burst, out var parsed))
        {
            return parsed;
        }

        var text = new StringBuilder(_held.ToString());
        _held.Clear();
        var events = new List<IInputEvent>();
        foreach (var key in burst)
        {
            if (key.KeyChar == '\0' && key.Key is not (default(ConsoleKey) or ConsoleKey.Escape))
            {
                events.AddRange(Parse(text.ToString()));
                text.Clear();
                text.Append(_held);
                _held.Clear();
                events.Add(InputKey.From(key));
                continue;
            }

            text.Append(InputChars.From([key]));
        }

        events.AddRange(Parse(text.ToString()));
        return events;
    }

    private static bool TryParsedKeys(
        IReadOnlyList<ConsoleKeyInfo> burst,
        out List<IInputEvent> events)
    {
        events = [];
        if (burst.Count == 0)
        {
            return false;
        }

        foreach (var key in burst)
        {
            if (key.Key == default || key.Key == ConsoleKey.Escape || key.KeyChar == EscapeChar)
            {
                events = [];
                return false;
            }
        }

        foreach (var key in burst)
        {
            events.Add(NormalizeKey(key));
        }

        return true;
    }

    private List<IInputEvent> Parse(string text)
    {
        var events = new List<IInputEvent>();
        var index = 0;
        while (index < text.Length)
        {
            if (_pasteOpen)
            {
                ConsumePaste(text, ref index, events);
                continue;
            }

            if (text[index] == EscapeChar)
            {
                if (!TryConsumeEscape(text, ref index, events))
                {
                    _held.Append(text.AsSpan(index));
                    return events;
                }

                continue;
            }

            if (text[index] == '\r')
            {
                events.Add(new InputKey(ConsoleKey.Enter, '\r', ConsoleModifiers.None));
                index++;
                if (index < text.Length && text[index] == '\n')
                {
                    index++;
                }

                continue;
            }

            events.Add(FromChar(text[index]));
            index++;
        }

        return events;
    }

    private void ConsumePaste(string text, ref int index, List<IInputEvent> events)
    {
        var end = text.IndexOf(PasteEnd, index, StringComparison.Ordinal);
        if (end < 0)
        {
            _paste.Append(text.AsSpan(index));
            index = text.Length;
            return;
        }

        _paste.Append(text, index, end - index);
        events.Add(new InputPaste(NormalizePaste(_paste.ToString())));
        _paste.Clear();
        _pasteOpen = false;
        index = end + PasteEnd.Length;
    }

    private bool TryConsumeEscape(string text, ref int index, List<IInputEvent> events)
    {
        if (index + 1 >= text.Length)
        {
            events.Add(new InputKey(ConsoleKey.Escape, EscapeChar, ConsoleModifiers.None));
            index++;
            return true;
        }

        var intro = text[index + 1];
        switch (intro)
        {
            case '[':
                return TryConsumeCsi(text, ref index, events);
            case 'O':
                return TryConsumeSs3(text, ref index, events);
            default:
                index += 2;
                events.Add(MetaKey(intro));
                return true;
        }
    }

    private bool TryConsumeCsi(string text, ref int index, List<IInputEvent> events)
    {
        if (text.AsSpan(index).StartsWith(PasteStart.AsSpan()))
        {
            _pasteOpen = true;
            index += PasteStart.Length;
            return true;
        }

        if (index + 2 >= text.Length)
        {
            return false;
        }

        if (text[index + 2] == '<')
        {
            return TryConsumeSgr(text, ref index, events);
        }

        if (text[index + 2] == 'M')
        {
            return TryConsumeX10(text, ref index, events);
        }

        var cursor = index + 2;
        while (cursor < text.Length && !IsCsiFinal(text[cursor]))
        {
            cursor++;
        }

        if (cursor >= text.Length)
        {
            return false;
        }

        var body = text[(index + 2)..cursor];
        var final = text[cursor];
        index = cursor + 1;
        if (TryMapCsi(body, final, out var mapped))
        {
            events.Add(mapped);
        }

        return true;
    }

    private static bool TryConsumeSs3(string text, ref int index, List<IInputEvent> events)
    {
        if (index + 2 >= text.Length)
        {
            return false;
        }

        var final = text[index + 2];
        index += 3;
        var key = final switch
        {
            'A' => ConsoleKey.UpArrow,
            'B' => ConsoleKey.DownArrow,
            'C' => ConsoleKey.RightArrow,
            'D' => ConsoleKey.LeftArrow,
            'H' => ConsoleKey.Home,
            'F' => ConsoleKey.End,
            'Q' => ConsoleKey.F2,
            'R' => ConsoleKey.F3,
            'S' => ConsoleKey.F4,
            _ => default
        };
        if (key != default)
        {
            events.Add(new InputKey(key, '\0', ConsoleModifiers.None));
        }

        return true;
    }

    private static bool TryConsumeSgr(string text, ref int index, List<IInputEvent> events)
    {
        var close = text.IndexOfAny(['M', 'm'], index + 3);
        if (close < 0)
        {
            return false;
        }

        var pressed = text[close] == 'M';
        var payload = text[(index + 3)..close];
        index = close + 1;
        var first = payload.IndexOf(';');
        if (first < 0 || !int.TryParse(payload.AsSpan(0, first), out var button))
        {
            return true;
        }

        // A modifier pressed after button-down must not strand the drag.
        if (!pressed || (button & X10MotionBit) != 0)
        {
            button &= ~MouseModifiers;
        }
        if (button == 0 || pressed && button is 2 or X10MotionBit)
        {
            var coordinates = payload[(first + 1)..].Split(';');
            if (coordinates.Length == 2 && int.TryParse(coordinates[0], out var x)
                && int.TryParse(coordinates[1], out var y) && x > 0 && y > 0)
            {
                AppendPointer(pressed ? button : 3, x - 1, y - 1, events);
            }
        }
        else if (pressed)
        {
            AppendVerticalWheel(button, events);
        }

        return true;
    }

    private static bool TryConsumeX10(string text, ref int index, List<IInputEvent> events)
    {
        if (index + X10SequenceLength > text.Length)
        {
            return false;
        }

        var button = text[index + 3] - X10Offset;
        AppendX10(button, text[index + 4], text[index + 5], events);
        index += X10SequenceLength;
        return true;
    }

    /// <summary>
    /// Unix ReadKey maps the X10 prefix ESC [ M to F1 and leaves the three
    /// payload bytes. Terminals that ignore SGR (1006) send clicks that way,
    /// and those bytes would otherwise land in the composer as ASCII.
    /// </summary>
    private static IReadOnlyList<ConsoleKeyInfo> OmitDotNetX10(
        IReadOnlyList<ConsoleKeyInfo> burst,
        out List<IInputEvent>? wheels)
    {
        wheels = null;
        // Windows reports X10 as ESC [ M plus three chars, already handled
        // below. Treating F1 as that prefix there would drop a real F1.
        if (OperatingSystem.IsWindows())
        {
            return burst;
        }

        for (var i = 0; i < burst.Count; i++)
        {
            if (IsDotNetX10Intro(burst[i]) && TryX10Button(burst, i + 1, out _))
            {
                wheels = [];
                break;
            }
        }

        if (wheels is null)
        {
            return burst;
        }

        var kept = new List<ConsoleKeyInfo>(burst.Count);
        for (var i = 0; i < burst.Count; i++)
        {
            if (IsDotNetX10Intro(burst[i]) && TryX10Button(burst, i + 1, out var button))
            {
                AppendX10(button, burst[i + 2].KeyChar, burst[i + 3].KeyChar, wheels);
                i += X10PayloadLength;
                continue;
            }

            kept.Add(burst[i]);
        }

        return kept;
    }

    private static bool IsDotNetX10Intro(ConsoleKeyInfo key) =>
        key.Key == ConsoleKey.F1
        && key.KeyChar == '\0'
        && key.Modifiers == ConsoleModifiers.None;

    private static bool TryX10Button(
        IReadOnlyList<ConsoleKeyInfo> burst,
        int index,
        out int button)
    {
        button = 0;
        if (index < 0 || index + X10PayloadLength > burst.Count)
        {
            return false;
        }

        var cb = burst[index].KeyChar;
        var cx = burst[index + 1].KeyChar;
        var cy = burst[index + 2].KeyChar;
        if (!IsX10Payload(cb, cx, cy))
        {
            return false;
        }

        button = cb - X10Offset;
        return true;
    }

    private static bool IsX10Payload(char cb, char cx, char cy)
    {
        if (cb < X10CoordMin || cx < X10CoordMin || cy < X10CoordMin)
        {
            return false;
        }

        var button = cb - X10Offset;
        if ((button & ~MouseModifiers) == X10MotionBit)
        {
            return true;
        }
        if ((button & ~127) != 0 || (button & X10MotionBit) != 0)
        {
            return false;
        }

        var low = button & 3;
        if ((button & WheelButtonBit) != 0)
        {
            return low <= HorizontalWheelBit;
        }

        return button < X10MotionBit;
    }

    private static void AppendX10(int button, char x, char y, List<IInputEvent> events)
    {
        if ((button & ~MouseModifiers) is 3 or X10MotionBit)
        {
            button &= ~MouseModifiers;
        }
        if (button is 0 or 2 or 3 or X10MotionBit && x > X10Offset && y > X10Offset)
        {
            AppendPointer(button, x - X10Offset - 1, y - X10Offset - 1, events);
        }
        else
        {
            AppendVerticalWheel(button, events);
        }
    }

    private static void AppendPointer(int button, int column, int row, List<IInputEvent> events)
    {
        events.Add(button == 0
            ? new InputClick(column, row)
            : new InputPointer(column, row, Released: button == 3, Right: button == 2));
    }

    private static void AppendVerticalWheel(int button, List<IInputEvent> events)
    {
        if ((button & (WheelButtonBit | HorizontalWheelBit)) != WheelButtonBit)
        {
            return;
        }

        var delta = (button & WheelDownBit) == 0 ? InputWheel.LineStep : -InputWheel.LineStep;
        events.Add(new InputWheel(delta));
    }

    private static bool TryMapCsi(string body, char final, out IInputEvent mapped)
    {
        mapped = null!;
        var parts = body.Split(';', StringSplitOptions.None);
        var first = ParseParam(parts, 0, 1);
        var second = ParseParam(parts, 1, 1);
        var modifiers = parts.Length >= 2 ? ModifiersFrom(second) : ConsoleModifiers.None;

        if (final == '~')
        {
            return TryMapTilde(first, parts, out mapped);
        }

        if (final == 'u')
        {
            return TryMapKitty(first, second, parts, out mapped);
        }

        if (final == 'Z')
        {
            mapped = new InputKey(ConsoleKey.Tab, '\t', ConsoleModifiers.Shift);
            return true;
        }

        var arrow = final switch
        {
            'Q' when body.Length == 0 => ConsoleKey.F2,
            'R' when body.Length == 0 => ConsoleKey.F3,
            'A' => ConsoleKey.UpArrow,
            'B' => ConsoleKey.DownArrow,
            'C' => ConsoleKey.RightArrow,
            'D' => ConsoleKey.LeftArrow,
            'H' => ConsoleKey.Home,
            'F' => ConsoleKey.End,
            'S' => ConsoleKey.F4,
            _ => default
        };
        if (arrow == default)
        {
            return false;
        }

        mapped = new InputKey(arrow, '\0', modifiers);
        return true;
    }

    private static bool TryMapTilde(int first, string[] parts, out IInputEvent mapped)
    {
        mapped = null!;
        if (first == 27 && parts.Length >= 3 && int.TryParse(parts[2], out var code))
        {
            mapped = code switch
            {
                13 => new InputKey(ConsoleKey.Enter, '\r', ConsoleModifiers.None),
                9 => new InputKey(ConsoleKey.Tab, '\t', ConsoleModifiers.None),
                8 or 127 => new InputKey(ConsoleKey.Backspace, '\b', ConsoleModifiers.None),
                _ => null!
            };
            return mapped is not null;
        }

        var key = first switch
        {
            1 or 7 => ConsoleKey.Home,
            2 => ConsoleKey.Insert,
            3 => ConsoleKey.Delete,
            4 or 8 => ConsoleKey.End,
            5 => ConsoleKey.PageUp,
            6 => ConsoleKey.PageDown,
            12 => ConsoleKey.F2,
            13 => ConsoleKey.F3,
            14 => ConsoleKey.F4,
            15 => ConsoleKey.F5,
            17 => ConsoleKey.F6,
            19 => ConsoleKey.F8,
            20 => ConsoleKey.F9,
            21 => ConsoleKey.F10,
            24 => ConsoleKey.F12,
            _ => default
        };
        if (key == default)
        {
            return false;
        }

        var modifiers = parts.Length >= 2 ? ModifiersFrom(ParseParam(parts, 1, 1)) : ConsoleModifiers.None;
        mapped = new InputKey(key, '\0', modifiers);
        return true;
    }

    private static bool TryMapKitty(int first, int second, string[] parts, out IInputEvent mapped)
    {
        mapped = null!;
        var modifiers = parts.Length >= 2 ? ModifiersFrom(second) : ConsoleModifiers.None;
        mapped = first switch
        {
            9 => new InputKey(ConsoleKey.Tab, '\t', modifiers),
            13 => new InputKey(ConsoleKey.Enter, '\r', modifiers),
            127 => new InputKey(ConsoleKey.Backspace, '\b', modifiers),
            _ => null!
        };
        return mapped is not null;
    }

    private static InputKey NormalizeKey(ConsoleKeyInfo key)
    {
        // Unix ReadKey reports Ctrl+J as Enter with LF. Keep that chord a newline.
        if (key.KeyChar == '\n' && key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            return new InputKey(ConsoleKey.J, key.KeyChar, key.Modifiers);
        }

        if (key.KeyChar == '\u0016'
            && !key.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            return new InputKey(
                ConsoleKey.V,
                key.KeyChar,
                key.Modifiers | ConsoleModifiers.Control);
        }

        return InputKey.From(key);
    }

    private static InputKey MetaKey(char intro)
    {
        if (intro is '\b' or '\u007f')
        {
            return new InputKey(ConsoleKey.Backspace, '\b', ConsoleModifiers.Alt);
        }

        var fromChar = FromChar(intro);
        return fromChar with { Modifiers = fromChar.Modifiers | ConsoleModifiers.Alt };
    }

    private static InputKey FromChar(char value)
    {
        if (value == ' ')
        {
            return new InputKey(ConsoleKey.Spacebar, value, ConsoleModifiers.None);
        }

        if (value == '\t')
        {
            return new InputKey(ConsoleKey.Tab, '\t', ConsoleModifiers.None);
        }

        if (value == '\r')
        {
            return new InputKey(ConsoleKey.Enter, '\r', ConsoleModifiers.None);
        }

        if (value == '\n')
        {
            return new InputKey(ConsoleKey.J, '\n', ConsoleModifiers.Control);
        }

        if (value is '\b' or '\u007f')
        {
            return new InputKey(ConsoleKey.Backspace, value, ConsoleModifiers.None);
        }

        if (value is >= '\u0001' and <= '\u001a')
        {
            var letter = (char)('A' + value - 1);
            return new InputKey((ConsoleKey)letter, value, ConsoleModifiers.Control);
        }

        if (value is >= 'A' and <= 'Z')
        {
            return new InputKey((ConsoleKey)value, value, ConsoleModifiers.Shift);
        }

        if (value is >= 'a' and <= 'z')
        {
            return new InputKey((ConsoleKey)char.ToUpperInvariant(value), value, ConsoleModifiers.None);
        }

        if (value is >= '0' and <= '9')
        {
            return new InputKey((ConsoleKey)value, value, ConsoleModifiers.None);
        }

        return new InputKey(default, value, ConsoleModifiers.None);
    }

    private static string NormalizePaste(string text)
    {
        var normalized = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch is '\n' or '\t')
            {
                builder.Append(ch);
            }
            else if (!char.IsControl(ch) && !TerminalText.NeedsReveal(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static int ParseParam(string[] parts, int index, int fallback)
    {
        if (index >= parts.Length || parts[index].Length == 0)
        {
            return fallback;
        }

        return int.TryParse(parts[index], out var value) ? value : fallback;
    }

    private static ConsoleModifiers ModifiersFrom(int code)
    {
        var bits = Math.Max(code, 1) - 1;
        var modifiers = ConsoleModifiers.None;
        if ((bits & 1) != 0)
        {
            modifiers |= ConsoleModifiers.Shift;
        }

        if ((bits & 2) != 0)
        {
            modifiers |= ConsoleModifiers.Alt;
        }

        if ((bits & 4) != 0)
        {
            modifiers |= ConsoleModifiers.Control;
        }

        return modifiers;
    }

    private static bool IsOrphanReport(string text)
    {
        if (text.Length < 2 || text[0] != '[')
        {
            return false;
        }

        var index = 0;
        while (index < text.Length)
        {
            if (!TrySkipReport(text, ref index))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TrySkipReport(string text, ref int index)
    {
        if (index >= text.Length || text[index] != '[')
        {
            return false;
        }

        if (text.AsSpan(index).StartsWith("[200~".AsSpan())
            || text.AsSpan(index).StartsWith("[201~".AsSpan()))
        {
            index += "[200~".Length;
            return true;
        }

        var cursor = index + 1;
        if (cursor >= text.Length)
        {
            return false;
        }

        if (text[cursor] == '<')
        {
            return TrySkipDelimited(text, cursor + 1, "Mm", requireSeparator: true, ref index);
        }

        if (text[cursor] == 'M')
        {
            if (cursor + X10PayloadLength >= text.Length
                || !IsX10Payload(
                    text[cursor + 1],
                    text[cursor + 2],
                    text[cursor + 3]))
            {
                return false;
            }

            index = cursor + 1 + X10PayloadLength;
            return true;
        }

        if (text[cursor] == '?')
        {
            return TrySkipDelimited(text, cursor + 1, "hl", requireSeparator: false, ref index);
        }

        if (text[cursor] is >= '0' and <= '9')
        {
            return TrySkipDelimited(text, cursor, "R", requireSeparator: true, ref index);
        }

        return false;
    }

    private static bool TrySkipDelimited(
        string text,
        int bodyStart,
        string finals,
        bool requireSeparator,
        ref int index)
    {
        var cursor = bodyStart;
        var sawSeparator = false;
        while (cursor < text.Length && text[cursor] is >= '0' and <= '9' or ';')
        {
            if (text[cursor] == ';')
            {
                sawSeparator = true;
            }

            cursor++;
        }

        if (cursor == bodyStart || cursor >= text.Length || finals.IndexOf(text[cursor]) < 0)
        {
            return false;
        }

        if (requireSeparator && !sawSeparator)
        {
            return false;
        }

        index = cursor + 1;
        return true;
    }

    private static bool IsCsiFinal(char value) =>
        value is >= '@' and <= '~';

    private static bool HasPrintable(string text)
    {
        foreach (var ch in text)
        {
            if (!char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsComposerBurst(IReadOnlyList<ConsoleKeyInfo> burst, string flat)
    {
        if (HasEditKey(burst))
        {
            return true;
        }

        return IsSingleTrailingNewline(flat);
    }

    private static bool HasEditKey(IReadOnlyList<ConsoleKeyInfo> burst)
    {
        foreach (var key in burst)
        {
            if (key.Key is ConsoleKey.Backspace or ConsoleKey.Delete)
            {
                return true;
            }

            if (key.KeyChar is '\b' or '\u007f')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSingleTrailingNewline(string flat)
    {
        var end = flat.Length;
        if (end >= 2 && flat[end - 2] == '\r' && flat[end - 1] == '\n')
        {
            end -= 2;
        }
        else if (end > 0 && flat[end - 1] is '\n' or '\r')
        {
            end--;
        }
        else
        {
            return false;
        }

        for (var i = 0; i < end; i++)
        {
            if (flat[i] is '\n' or '\r')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsOnlyEdits(IReadOnlyList<ConsoleKeyInfo> burst)
    {
        foreach (var key in burst)
        {
            if (key.Key is not (ConsoleKey.Backspace or ConsoleKey.Delete)
                && key.KeyChar is not ('\b' or '\u007f'))
            {
                return false;
            }
        }

        return true;
    }
}
