namespace CrystalCode.Display.Cards;

internal sealed class SidebarTabs(bool agents, bool pursue)
{
    internal (int Row, int Start, int End)? PageCounter { get; set; }

    internal Dictionary<int, string> SectionRows { get; } = [];

    internal bool HitPage(int row, int column) =>
        PageCounter is { } counter && row == counter.Row && column >= counter.Start && column < counter.End;

    internal string[] Names { get; } = ["Todos", "Session", .. agents ? new[] { "Agents" } : Array.Empty<string>(),
        .. pursue ? new[] { "Pursue" } : Array.Empty<string>()];

    internal string Active(bool session, string? extra) =>
        extra is "Agents" or "Pursue" && Names.Contains(extra) ? extra : session ? "Session" : "Todos";

    internal IEnumerable<(string Name, string Label, int Start)> Positions(int width)
    {
        var gap = Names.Length == 2 ? 3 : 1;
        var compact = string.Join(" ", Names).Length > width - 5;
        var start = 4;
        foreach (var name in Names)
        {
            var label = compact ? name switch { "Todos" => "Todo", "Session" => "Info", _ => name } : name;
            yield return (name, label, start);
            start += label.Length + gap;
        }
    }

    internal string? Hit(int width, int column)
    {
        foreach (var (name, label, start) in Positions(width))
        {
            if (column >= start && column < start + label.Length)
            {
                return name;
            }
        }
        return null;
    }
}
