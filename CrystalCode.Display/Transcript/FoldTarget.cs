namespace CrystalCode.Display.Transcript;

internal sealed record FoldTarget(int Index, string Role, int Row, int Height, bool Open, int Indent = 0)
{
    // The preview body contributes to scroll height but only the heading is clickable.
    internal int PreviewRows { get; init; }

    internal bool Contains(int row, int column) =>
        column >= Indent + 2 && row >= Row && row < Row + Height;

    internal (int Index, string Role) Key => (Index, Role);
}
