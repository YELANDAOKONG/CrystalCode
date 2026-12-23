using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using CrystalCode.Engine.Configuration;

namespace CrystalCode.Terminal;

internal sealed class StatusLineMenu
{
    private static readonly SettingsPage StatusMenu = new("Status line",
        "Up/Down select    Enter or click edit    Esc back", 6, (0, "Appearance"), (2, "Content"))
        { PinnedRows = 2 };

    internal SettingsPage? Page { get; private set; }
    internal StatusLineSettings Settings { get; set; } = new();
    internal StatusLineSettings? Pending { get; set; }
    internal string? Error { get; set; }
    private int _menuRow;
    private string[] _statusChoices = [];
    private int _availableFields;
    private bool _orderingFields;
    private int? _movingField;
    internal Func<IReadOnlyList<string>>? ListFields { get; set; }

    internal void Open()
    {
        Page = StatusMenu;
        Error = null;
        _movingField = null;
    }

    internal void Close()
    {
        Page = null;
        _movingField = null;
    }

    internal int Back()
    {
        Error = null;
        _movingField = null;
        if (Page == StatusMenu)
        {
            Close();
            return LayoutMenu.StatusLineRow;
        }
        Page = StatusMenu;
        return _orderingFields ? 3 : 2;
    }

    private void OpenStatusFields(bool order)
    {
        _orderingFields = order;
        _menuRow = 0;
        _movingField = null;
        if (order)
        {
            Page = new SettingsPage("Field order",
                "Left/Right move    Enter or click pick and place    Esc back", Settings.Fields.Count + 1)
                { PinnedRows = 1, NumberItems = true };
            return;
        }

        var available = ListFields?.Invoke() ?? StatusLineSettings.AvailableFields;
        _availableFields = available.Count;
        var groups = available.GroupBy(FieldGroup).ToList();
        var missing = Settings.Fields.Except(available).ToArray();
        var choices = new List<string>(available.Count + missing.Length);
        var headings = new List<(int Start, string Title)>();
        foreach (var group in groups)
        {
            headings.Add((choices.Count, group.Key));
            choices.AddRange(group);
        }
        if (missing.Length > 0)
        {
            headings.Add((choices.Count, "Unavailable"));
            choices.AddRange(missing);
        }
        _statusChoices = [.. choices];
        Page = new SettingsPage("Status line fields",
            "Up/Down or wheel select    Space or click toggle    Esc back", _statusChoices.Length + 1, [.. headings])
            { PinnedRows = 1, ShowActiveGroup = true };
    }

    private static string FieldGroup(string field)
    {
        if (!StatusLineSettings.AvailableFields.Contains(field))
        {
            return "Plugins";
        }
        if (field.StartsWith("approval-", StringComparison.Ordinal) || field.StartsWith("extended-", StringComparison.Ordinal))
        {
            return "Review";
        }
        if (field.StartsWith("request-cache-", StringComparison.Ordinal) || field.StartsWith("session-cache-", StringComparison.Ordinal)
            || field == "attachment-upload-reuse")
        {
            return "Cache";
        }
        return field switch
        {
            "context-window" or "context-used" or "context-left" or "context-tokens" or "context-compaction-headroom"
                or "token-estimator" or "streaming-token-estimate"
                or "request-input" or "request-output" or "request-total"
                or "session-input" or "session-output" or "session-total" => "Context and tokens",
            "request-first-token" or "request-output-rate" or "elapsed" => "Performance",
            "activity" or "tools" or "queued" or "agents" or "agents-running" or "bash-running" or "todo-progress"
                or "turn-model-budget" or "turn-tool-budget" or "pursue-status" or "pursue-checks"
                or "pursue-continuations" => "Activity",
            _ => "Session"
        };
    }

    internal IReadOnlyList<PaintLine> Paint(int selected, int width, int height)
    {
        List<(string Label, string Value, string Hint)> items = [];
        var fields = Settings.Fields;
        if (Page == StatusMenu)
        {
            items.Add(("Custom status line", Settings.Enabled ? "On" : "Off", "Turn off to use the adaptive status line."));
            items.Add(("Title case", Settings.TitleCase ? "On" : "Off", "Capitalize custom mode and prompt set names."));
            items.Add(("Fields", $"{fields.Count} selected  ›", "Choose fields. Editing enables the custom line."));
            items.Add(("Field order", "Edit  ›", "Move selected fields. Editing enables the custom line."));
            items.Add(("Reset", "Default fields", "Restore fields and clear width rules. Keep both switches unchanged."));
        }
        else if (_orderingFields)
        {
            for (var index = 0; index < fields.Count; index++)
            {
                var value = _movingField == index ? "Picked up" : _movingField.HasValue ? "Move here" : "";
                items.Add((fields[index], value, "Move this field to a different position."));
            }
        }
        else
        {
            for (var index = 0; index < _statusChoices.Length; index++)
            {
                var field = _statusChoices[index];
                var rule = Settings.Rules.FirstOrDefault(item => item.Field == field);
                var hint = index >= _availableFields ? "Plugin unavailable. Removed fields need the plugin to be added again."
                    : rule?.Keep == true ? "Keep on narrow screens."
                    : rule?.HideBelow is int limit ? $"Hide below {limit} columns."
                    : "Show when available. Removing a field clears its width rules.";
                items.Add((field, fields.Contains(field) ? "On" : "Off", hint));
            }
        }
        items.Add(("Back", "‹", Page == StatusMenu ? "Return to transcript layout." : "Return to status line settings."));
        return Page!.Paint(items, selected, width, height, Error);
    }

    internal int Change(int row, ConsoleKey key)
    {
        _menuRow = row;
        ChangeSelection(key);
        return _menuRow;
    }

    private void ChangeSelection(ConsoleKey key)
    {
        Error = null;
        var arrow = key is ConsoleKey.LeftArrow or ConsoleKey.RightArrow;
        if (_menuRow == Page!.Count - 1)
        {
            if (!arrow)
            {
                _menuRow = Back();
            }
            return;
        }

        if (Page == StatusMenu)
        {
            switch (_menuRow)
            {
                case 0:
                    Pending = Settings.WithEnabled(arrow ? key == ConsoleKey.RightArrow : !Settings.Enabled);
                    break;
                case 1:
                    Pending = Settings.WithTitleCase(arrow ? key == ConsoleKey.RightArrow : !Settings.TitleCase);
                    break;
                case 2:
                case 3:
                    OpenStatusFields(_menuRow == 3);
                    break;
                case 4 when !arrow:
                    Pending = Settings.Reset();
                    break;
                default:
                    break;
            }
            return;
        }

        var fields = Settings.Fields.ToList();
        if (_orderingFields)
        {
            var from = _movingField ?? _menuRow;
            if (arrow)
            {
                _menuRow = Math.Clamp(from + (key == ConsoleKey.LeftArrow ? -1 : 1), 0, fields.Count - 1);
            }
            else if (_movingField is null)
            {
                _movingField = from;
                return;
            }
            _movingField = null;
            if (from == _menuRow)
            {
                return;
            }
            var field = fields[from];
            fields.RemoveAt(from);
            fields.Insert(_menuRow, field);
        }
        else
        {
            var field = _statusChoices[_menuRow];
            var selected = fields.Contains(field);
            if (arrow && selected == (key == ConsoleKey.RightArrow))
            {
                return;
            }
            if (!selected && _menuRow >= _availableFields)
            {
                Error = "Load the plugin before adding this field.";
                return;
            }
            if (!selected)
            {
                fields.Add(field);
            }
            else if (fields.Count == 1)
            {
                Error = "Keep at least one field or turn off the custom status line.";
                return;
            }
            else
            {
                fields.Remove(field);
            }
        }
        Pending = Settings.WithFields(fields);
    }
}
