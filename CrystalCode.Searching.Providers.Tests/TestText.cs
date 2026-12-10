namespace CrystalCode.Searching.Providers.Tests;

internal static class TestText
{
    public static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
