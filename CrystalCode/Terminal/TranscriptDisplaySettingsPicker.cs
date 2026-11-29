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
                _renderer.SetOverlay(Render(_renderer.TranscriptDisplaySettings, _selected));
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

    internal static IReadOnlyList<string> Render(TranscriptDisplaySettings settings, int selected)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var values = new[]
        {
            ("Before Tool Calls", ModeLabel(settings.ToolCalls)),
            ("Before Thinking", ModeLabel(settings.Thinking)),
            ("Thinking and Tool Steps", ModeLabel(settings.Process)),
            ("Reopen On New Reply", settings.ReopenOnNewReply ? "On" : "Off")
        };
        var lines = new List<string>
        {
            "Transcript Display",
            "Up/Down Select  Left/Right Change  Enter Change  Esc Close",
            string.Empty
        };
        for (var index = 0; index < values.Length; index++)
        {
            var (label, value) = values[index];
            lines.Add($"{(index == selected ? ">" : " ")} {label,-26} {value}");
        }

        lines.Add(string.Empty);
        lines.Add("Keep Latest folds older steps as newer ones appear.");
        lines.Add("Collapse When Done folds steps when the reply finishes.");
        return lines;
    }

    private static string ModeLabel(AutoFoldMode mode) =>
        mode switch
        {
            AutoFoldMode.KeepLatest => "Keep Latest",
            AutoFoldMode.CollapseWhenDone => "Collapse When Done",
            _ => "Off"
        };
}
