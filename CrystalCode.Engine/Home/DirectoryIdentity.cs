using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Compares directory paths. A workspace at the home directory makes its
/// project <c>.crystal</c> directory the same directory as Home.
/// </summary>
internal static class DirectoryIdentity
{
    public static bool Same(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        second = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        if (string.Equals(first, second, comparison))
        {
            return true;
        }

        if (!Directory.Exists(first) || !Directory.Exists(second))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Workspace.Canonicalize(first)),
                Path.TrimEndingDirectorySeparator(Workspace.Canonicalize(second)),
                comparison);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
