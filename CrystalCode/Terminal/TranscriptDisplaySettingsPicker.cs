using Spectre.Console;

using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

internal sealed class TranscriptDisplaySettingsPicker
{
    private static readonly string[] ModeLabels = ["Off", "Keep Latest", "Collapse When Done"];
    private readonly SessionRenderer _renderer;
    private readonly TranscriptDisplaySettingsStore _store;
    private int _selected;

    public TranscriptDisplaySettingsPicker(SessionRenderer renderer, TranscriptDisplaySettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(store);
        _renderer = renderer;
        _store = store;
    }

    public async Task OpenAsync(CancellationToken cancellationToken)
    {
        _selected = 0;
        _renderer.PauseComposer();
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _renderer.SetFullPageOverlay((width, height) =>
                    Render(_renderer.TranscriptDisplaySettings, _selected, width, height));
                var key = await _renderer.ReadKeyAsync(scrollPlainArrows: false, cancellationToken);
                if (key.Modifiers != ConsoleModifiers.None)
                {
                    continue;
                }

                switch (key.Key)
                {
                    case ConsoleKey.Escape:
                    case ConsoleKey.F4:
                        return;
                    case ConsoleKey.UpArrow:
                        _selected = Math.Max(0, _selected - 1);
                        break;
                    case ConsoleKey.DownArrow:
                        _selected = Math.Min(3, _selected + 1);
                        break;
                    case ConsoleKey.LeftArrow:
                        Update(-1);
                        break;
                    case ConsoleKey.RightArrow:
                    case ConsoleKey.Enter:
                    case ConsoleKey.Spacebar:
                        Update(1);
                        break;
                    default:
                        break;
                }
            }
        }
        finally
        {
            _renderer.ClearOverlay();
            _renderer.ResumeComposer();
        }
    }

    private void Update(int direction)
    {
        var current = _renderer.TranscriptDisplaySettings;
        var next = _selected switch
        {
            0 => current with { ToolCalls = Next(current.ToolCalls, direction) },
            1 => current with { Thinking = Next(current.Thinking, direction) },
            2 => current with { Process = Next(current.Process, direction) },
            3 => current with { ReopenOnNewReply = !current.ReopenOnNewReply },
            _ => current
        };
        _store.Save(next);
        _renderer.SetTranscriptDisplaySettings(next);
    }

    private static AutoFoldMode Next(AutoFoldMode current, int direction)
    {
        var next = ((int)current + direction + ModeLabels.Length) % ModeLabels.Length;
        return (AutoFoldMode)next;
    }

    internal static IReadOnlyList<PaintLine> Render(
        TranscriptDisplaySettings settings,
        int selected,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(settings);
        width = Math.Max(4, width);
        height = Math.Max(2, height);
        var lines = Enumerable.Range(0, height)
            .Select(_ => FrameContent(width, string.Empty, Theme.Chrome))
            .ToArray();
        var values = new[]
        {
            ("Before Tool Calls", ModeLabel(settings.ToolCalls), "Fold earlier tool-call sections as new ones appear or complete."),
            ("Before Thinking", ModeLabel(settings.Thinking), "Fold earlier thinking sections as new ones appear or complete."),
            ("Thinking and Tool Steps", ModeLabel(settings.Process), "Fold mixed thinking and tool sections together."),
            ("Reopen On New Reply", settings.ReopenOnNewReply ? "On" : "Off",
                "Reopen automatically folded sections when a new reply starts.")
        };
        lines[0] = FrameBorder(width, "Transcript Display", top: true);
        var row = 1;
        Add("Up/Down Select  Left/Right Change  Enter Change  Esc Close", Theme.Muted);
        row++;
        Add("Automatic Folding", Theme.Accent);
        row++;
        for (var index = 0; index < values.Length; index++)
        {
            var (label, value, description) = values[index];
            var marker = index == selected ? ">" : " ";
            Add($"{marker} {label}  {value}", index == selected ? $"bold {Theme.Accent}" : Theme.Chrome);
            Add($"  {description}", Theme.Muted);
        }

        Add("Off keeps sections expanded. Keep Latest folds older sections.", Theme.Muted);
        Add("Collapse When Done folds sections after the reply completes.", Theme.Muted);
        var footerRow = height - 2;
        lines[footerRow] = FrameContent(width,
            "↑/↓ Select  ←/→ Change  Enter Change  Esc Close", Theme.Accent);
        lines[^1] = FrameBorder(width, string.Empty, top: false);
        return lines;

        void Add(string text, string color)
        {
            if (row < height - 1)
            {
                lines[row++] = FrameContent(width, text, color);
            }
        }
    }

    private static PaintLine FrameBorder(int width, string title, bool top)
    {
        var edgeLeft = top ? '╭' : '╰';
        var edgeRight = top ? '╮' : '╯';
        var available = Math.Max(0, width - 2);
        var label = title.Length == 0 ? string.Empty : $"─ {title} ";
        label = TextWidth.Truncate(label, available);
        var fill = Math.Max(0, available - TextWidth.Measure(label));
        var text = $"{edgeLeft}{label}{new string('─', fill)}{edgeRight}";
        return PaintLine.Colored(Theme.Chrome, text).Fit(width);
    }

    private static PaintLine FrameContent(int width, string text, string color)
    {
        var innerWidth = Math.Max(0, width - 4);
        var content = TextWidth.Truncate(text, innerWidth);
        var padded = content + new string(' ', Math.Max(0, innerWidth - TextWidth.Measure(content)));
        return PaintLine.Colored(color, $"│ {padded} │").Fit(width);
    }

    private static string ModeLabel(AutoFoldMode mode) =>
        mode switch
        {
            AutoFoldMode.KeepLatest => "Keep Latest",
            AutoFoldMode.CollapseWhenDone => "Collapse When Done",
            _ => "Off"
        };
}
