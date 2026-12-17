using Xunit;

using CrystalCode.Display.Paint;
using CrystalCode.Engine.Home;
using CrystalCode.Terminal;
using CrystalCode.Tests.Commands;

namespace CrystalCode.Tests.Terminal;

[Collection(ConsoleStateCollection.Name)]
public sealed class ThemeReloadTests : IDisposable
{
    public void Dispose() => Theme.Reset();

    [Fact]
    public void ReloadTheme_RereadsParentsAndPreservesTheLastGoodPaletteOnFailure()
    {
        using var directory = new TemporaryDirectory();
        var home = new CrystalHome(directory.Root);
        Directory.CreateDirectory(home.ThemesDirectory);
        using var renderer = new SessionRenderer();
        var projection = new SessionProjection(renderer, home);
        var parent = Path.Combine(home.ThemesDirectory, "base.json");
        File.WriteAllText(parent, """{"extends":"light","palette":{"ink":"red"}}""");
        File.WriteAllText(Path.Combine(home.ThemesDirectory, "paper.json"),
            """{"extends":"base","heading":"bold $ink"}""");

        Assert.Null(projection.ReloadTheme("paper"));
        Assert.Equal("#6b7280", Theme.Chrome);
        Assert.Equal("bold red", Theme.Heading);
        File.WriteAllText(parent, """{"palette":{"ink":"blue"}}""");
        Assert.Null(projection.ReloadTheme("paper"));
        Assert.Equal("bold blue", Theme.Heading);
        File.WriteAllText(parent, """{"palette":{"ink":"invalid-color"}}""");
        Assert.NotNull(projection.ReloadTheme("paper"));
        Assert.Equal("bold blue", Theme.Heading);
        File.Delete(parent);
        Assert.NotNull(projection.ReloadTheme("paper"));
        Assert.Equal("bold blue", Theme.Heading);
    }
}
