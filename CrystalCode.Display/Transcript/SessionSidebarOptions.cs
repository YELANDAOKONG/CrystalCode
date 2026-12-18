using System.Collections.Immutable;

using CrystalCode.Display.Cards;

namespace CrystalCode.Display.Transcript;

internal sealed record SessionSidebarOptions(
    bool Compact = false,
    string Preset = "Default",
    int Spacing = 1,
    bool Folding = false,
    ImmutableHashSet<string>? CustomFields = null,
    ImmutableHashSet<string>? Collapsed = null,
    ImmutableList<string>? GroupOrder = null)
{
    internal static readonly SessionSidebarOptions Default = new();
    internal static readonly ImmutableArray<SidebarSection> Groups = [.. SessionFields.Sections(new())];

    internal IEnumerable<SidebarSection> Ordered(IEnumerable<SidebarSection> groups)
    {
        if (GroupOrder is not { Count: > 0 } order)
        {
            return groups;
        }

        // Stable ordering leaves newly introduced groups at the end in their original order.
        return groups.OrderBy(group =>
        {
            var index = order.IndexOf(group.Title);
            return index >= 0 ? index : int.MaxValue;
        });
    }

    internal SessionSidebarOptions MoveGroup(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Groups.Length || to >= Groups.Length)
        {
            return this;
        }
        var order = Ordered(Groups).Select(group => group.Title).ToImmutableList();
        var moved = order.RemoveAt(from).Insert(to, order[from]);
        return this with { GroupOrder = moved.SequenceEqual(Groups.Select(group => group.Title)) ? null : moved };
    }

    internal bool Visible(string group, string field) => Preset switch
    {
        "Full" => true,
        "Custom" when CustomFields is not null => CustomFields.Contains(Key(group, field)),
        _ when group is "Session" or "Models" or "Capabilities" or "Performance" or "Tool outcomes" => false,
        _ when group == "Context" && field is not ("Used" or "Tokens" or "Capacity") => false,
        _ when group is "Session tokens" or "Last request tokens" && field == "Reasoning" => false,
        _ when group is "Session cache" or "Last request cache" && field is not ("Hit rate" or "Read" or "Write" or "Miss") => false,
        _ when group == "Activity" && field is not ("Status" or "Elapsed" or "Tools" or "Queued" or "Agents") => false,
        "Minimal" => group switch
        {
            "Current session" => field is "Model" or "Mode",
            "Last request cache" => field == "Hit rate",
            _ => group is "Context" or "Last request tokens"
        },
        "Standard" => group switch
        {
            "Current session" => field is "Model" or "Mode" or "Approval" or "Thinking",
            _ => group is not ("Workspace and session" or "Activity")
        },
        _ => true
    };

    internal SessionSidebarOptions ToggleFields(SidebarSection group, string? field = null)
    {
        var selected = Groups.SelectMany(section => section.Fields
            .Where(item => Visible(section.Title, item.Label))
            .Select(item => Key(section.Title, item.Label))).ToImmutableHashSet();
        var keys = group.Fields.Where(item => field is null || field == item.Label)
            .Select(item => Key(group.Title, item.Label)).ToArray();
        return this with
        {
            Preset = "Custom",
            CustomFields = keys.All(selected.Contains) ? selected.Except(keys) : selected.Union(keys)
        };
    }

    internal SessionSidebarOptions ToggleFold(string title)
    {
        var folded = Collapsed ?? ImmutableHashSet<string>.Empty;
        return this with { Collapsed = folded.Contains(title) ? folded.Remove(title) : folded.Add(title) };
    }

    private static string Key(string group, string field) => $"{group}.{field}";
}
