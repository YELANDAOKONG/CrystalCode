using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Cards;

internal static class SessionUsageTable
{
    private const int LabelWidth = 8;

    internal static bool Fits((string Label, string Value)[] last, (string Label, string Value)[] session, int width)
    {
        var column = (width - LabelWidth) / 2;
        return last.All(field => field.Value.Length < column)
            && session.All(field => field.Value.Length < width - LabelWidth - column);
    }

    internal static string Columns(int width) =>
        "Last" + "Session".PadLeft(width - LabelWidth - (width - LabelWidth) / 2);

    internal static IEnumerable<PaintLine> Rows(SidebarSection group, (string Label, string Value)[] last,
        (string Label, string Value)[] session, int width)
    {
        var column = (width - LabelWidth) / 2;
        foreach (var (label, _) in group.Fields)
        {
            var left = last.FirstOrDefault(field => field.Label == label).Value ?? "";
            var right = session.FirstOrDefault(field => field.Label == label).Value ?? "";
            if (left.Length > 0 || right.Length > 0)
            {
                var caption = label switch { "Reasoning" => "Reason", "Miss rate" => "Miss %", _ => label };
                yield return PaintLine.Colored(Theme.Chrome, caption.PadRight(LabelWidth)
                    + left.PadLeft(column) + right.PadLeft(width - LabelWidth - column));
            }
        }
    }
}
