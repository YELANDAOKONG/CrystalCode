namespace CrystalCode.Engine.Sessions;

/// <summary>
/// The <c>--select</c> flag a side model command accepts to change the
/// selection without changing its on or off switch.
/// </summary>
internal static class SideModelSelectionFlag
{
    public static bool Take(ref string selection)
    {
        var flag = SessionOptionCatalog.SideModelSelectionFlag;
        if (!selection.StartsWith(flag, StringComparison.OrdinalIgnoreCase)
            || (selection.Length > flag.Length && !char.IsWhiteSpace(selection[flag.Length])))
        {
            return false;
        }

        selection = selection[flag.Length..].TrimStart();
        return true;
    }
}
