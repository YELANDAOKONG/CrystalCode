using System.Globalization;

using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Sessions;

internal static class PromptAttachmentReport
{
    public static TranscriptDocument Create(
        PromptResolution resolution,
        bool enabled,
        IReadOnlyList<string> forcedNames,
        string? change = null)
    {
        var rows = new List<IReadOnlyList<string>>();
        var details = new List<IReadOnlyList<string>>();
        var activeCount = 0;
        foreach (var entry in resolution.Attachments)
        {
            var position = entry.Effective ? (++activeCount).ToString(CultureInfo.InvariantCulture) : "-";
            var state = entry.Effective
                ? (forcedNames.Contains(entry.Name, StringComparer.Ordinal) ? "Forced" : "Active")
                : (entry.Enabled ? "Inactive" : "Disabled");
            rows.Add([position, entry.Name, state, Source(entry.Source)]);
            var detail = Details(entry);
            if (detail.Length > 0)
            {
                details.Add([entry.Name, detail]);
            }
        }

        var blocks = new List<TranscriptDocumentBlock>();
        if (change is not null)
        {
            blocks.Add(new("paragraph", [], [], [change], 0));
        }

        blocks.Add(new("keyValues", [],
        [
            ["Process", enabled ? "On" : "Off"],
            ["Active", string.Create(CultureInfo.InvariantCulture, $"{activeCount} of {rows.Count}")]
        ], [], 0));
        blocks.Add(rows.Count == 0
            ? new("paragraph", [], [], ["No prompt attachments found."], 0)
            : new("table", ["#", "Name", "State", "Source"], rows.AsReadOnly(), [], 0));
        if (details.Count > 0)
        {
            blocks.Add(new("keyValues", [], details.AsReadOnly(), [], 0));
        }

        return new TranscriptDocument("Prompt Attachments", blocks.AsReadOnly());
    }

    public static string ActiveSummary(PromptResolution resolution)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        var names = new List<string>();
        foreach (var entry in resolution.Attachments)
        {
            if (entry.Effective)
            {
                names.Add(entry.Name);
            }
        }

        return string.Join(", ", names);
    }

    private static string Details(PromptAttachmentEntry entry)
    {
        var title = SingleLine(entry.Title);
        var description = SingleLine(entry.Description);
        return (title.Length > 0 && title != entry.Name, description.Length > 0) switch
        {
            (true, true) => $"{title}: {description}",
            (true, false) => title,
            (false, true) => description,
            _ => string.Empty
        };
    }

    private static string SingleLine(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Source(PromptAttachmentSource source) =>
        source switch
        {
            PromptAttachmentSource.Home => "Home",
            PromptAttachmentSource.Workspace => "Workspace",
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
}
