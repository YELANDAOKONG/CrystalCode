using CrystalCode.Display.Cards;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Transcript;

internal sealed class SessionSidebarMenu(SidebarSection? group = null)
{
    internal const int FirstGroup = 4;
    internal bool EditingFields => group is not null;
    internal SettingsPage Page { get; } = group is null
        ? new("Session sidebar", "Arrows change    Enter edit    Space toggle group    Esc back",
            FirstGroup + SessionSidebarOptions.Groups.Length + 1, (0, "Appearance"), (FirstGroup, "Fields")) { PinLastItem = true }
        : new(group.Title, "Up/Down select    Space or click toggle    Esc back",
            group.Fields.Length + 2, (0, "Visibility")) { PinLastItem = true };

    internal IReadOnlyList<PaintLine> Paint(SessionSidebarOptions options, int selected, int width, int height, string? error)
    {
        List<(string Label, string Value, string Hint)> items = [];
        if (group is null)
        {
            items.Add(("Layout", options.Compact ? "Compact" : "Classic", "Compact compares request and session usage side by side."));
            items.Add(("Content", options.Preset, "Choose a preset or restore your custom fields."));
            items.Add(("Section spacing", options.Spacing.ToString(), "Set the number of blank lines between sections."));
            items.Add(("Section folding", options.Folding ? "On" : "Off", "Enable clicks on headings to collapse or expand sections."));
            foreach (var section in SessionSidebarOptions.Groups)
            {
                items.Add((section.Title, Selection(section) + "  ›", "Enter or click edits fields. Space toggles the group."));
            }
        }
        else
        {
            items.Add(("All fields", Selection(group), "Show or hide the entire group."));
            foreach (var field in group.Fields)
            {
                items.Add((field.Label, options.Visible(group.Title, field.Label) ? "On" : "Off",
                    "Show when available. Changes select Custom."));
            }
        }
        items.Add(("Back", "‹", "Return to the previous menu."));
        return Page.Paint(items, selected, width, height, error);

        string Selection(SidebarSection section)
        {
            var count = section.Fields.Count(field => options.Visible(section.Title, field.Label));
            return count == 0 ? "Off" : count == section.Fields.Length ? "All" : $"{count}/{section.Fields.Length}";
        }
    }

    internal SessionSidebarOptions Change(SessionSidebarOptions options, int index, int direction)
    {
        if (group is not null)
        {
            return options.ToggleFields(group, index == 0 ? null : group.Fields[index - 1].Label);
        }
        return index switch
        {
            0 => options with { Compact = !options.Compact },
            1 => options with { Preset = NextPreset(options.Preset, direction) },
            2 => options with { Spacing = (options.Spacing + 3 + direction) % 3 },
            3 => options with { Folding = !options.Folding },
            _ => options.ToggleFields(SessionSidebarOptions.Groups[index - FirstGroup])
        };
    }

    private static string NextPreset(string current, int direction)
    {
        string[] presets = ["Default", "Standard", "Minimal", "Full", "Custom"];
        return presets[(Array.IndexOf(presets, current) + direction + presets.Length) % presets.Length];
    }
}
