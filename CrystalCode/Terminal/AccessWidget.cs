using Spectre.Console;
using Spectre.Console.Rendering;

using CrystalCode.Display.Paint;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;

namespace CrystalCode.Terminal;

internal static class AccessWidget
{
    public static IRenderable Create(AccessListing listing)
    {
        var rows = new List<IRenderable>();
        if (listing.Workspace is { } workspace)
        {
            rows.Add(new Text("Workspace", Style.Parse(Theme.Chrome)));
            rows.Add(Directories([workspace]));
            if (!listing.Rules.IsEmpty)
            {
                rows.Add(Text.Empty);
                rows.Add(new Text("Session directories", Style.Parse(Theme.Chrome)));
                rows.Add(Directories(listing.Rules));
            }

            rows.Add(Text.Empty);
            rows.Add(new Text(AccessListing.Scope, Style.Parse(Theme.Muted)));
            return StatusWidget.Card("Directory access", new Rows(rows));
        }

        return StatusWidget.Card("Default directories", listing.Rules.IsEmpty
            ? new Text(AccessListing.EmptyDefaults, Style.Parse(Theme.Muted))
            : Directories(listing.Rules));
    }

    private static Grid Directories(IEnumerable<DirectoryAccess> rules)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().Width(5).PadRight(2));
        grid.AddColumn();
        foreach (var rule in rules)
        {
            var mode = rule.Mode == "read"
                ? new Text("Read", Style.Parse(Theme.Accent))
                : new Text("Write", Style.Parse(Theme.Ok));
            grid.AddRow(mode, new Text(rule.Path));
        }

        return grid;
    }
}
