using Spectre.Console;
using Spectre.Console.Rendering;

using CrystalCode.Display.Paint;
using CrystalCode.Engine.Events;

namespace CrystalCode.Terminal;

internal static class ModelsWidget
{
    public static IRenderable Create(ModelsReported report)
    {
        var rows = new List<IRenderable>();
        foreach (var group in report.Models.GroupBy(entry => entry.Provider.Value))
        {
            if (rows.Count > 0)
            {
                rows.Add(Text.Empty);
            }

            rows.Add(new Text(group.Key, Style.Parse(Theme.Chrome)));
            foreach (var entry in group)
            {
                rows.Add(entry == report.Current
                    ? new Text("  " + entry.Model + "  (current)", Style.Parse(Theme.Ok))
                    : new Text("  " + entry.Model));
            }
        }

        return StatusWidget.Card("Models", new Rows(rows));
    }
}
