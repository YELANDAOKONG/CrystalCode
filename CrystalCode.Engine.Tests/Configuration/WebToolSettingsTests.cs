using CrystalCode.Engine.Configuration;

using Xunit;

namespace CrystalCode.Engine.Tests.Configuration;

public sealed class WebToolSettingsTests
{
    [Fact]
    public void Default_IsOnWithFallbackOff()
    {
        var settings = WebToolSettings.Default;

        Assert.True(settings.Enabled);
        Assert.Null(settings.Provider);
        Assert.False(settings.Fallback);
        Assert.Empty(settings.FallbackOrder);
        Assert.True(settings.IsDefault);
    }

    [Fact]
    public void Constructor_NormalizesNamesAndDropsDuplicates()
    {
        var settings = new WebToolSettings(provider: " Exa ", fallbackOrder: ["Tavily", "tavily", "jina"]);

        Assert.Equal("exa", settings.Provider);
        Assert.Equal(["tavily", "jina"], settings.FallbackOrder);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad name")]
    [InlineData("a/b")]
    public void Constructor_RejectsAnInvalidProviderName(string name) =>
        Assert.Throws<ArgumentException>(() => new WebToolSettings(provider: name));

    [Fact]
    public void Equality_ComparesTheOrderByValue()
    {
        Assert.Equal(
            new WebToolSettings(fallbackOrder: ["a", "b"]),
            new WebToolSettings(fallbackOrder: ["a", "b"]));
        Assert.NotEqual(
            new WebToolSettings(fallbackOrder: ["a", "b"]),
            new WebToolSettings(fallbackOrder: ["b", "a"]));
    }

    [Fact]
    public void With_ChangesOneFieldAndKeepsTheRest()
    {
        var settings = new WebToolSettings(true, "exa", true, ["tavily"]).WithEnabled(false);

        Assert.False(settings.Enabled);
        Assert.Equal("exa", settings.Provider);
        Assert.True(settings.Fallback);
        Assert.Equal(["tavily"], settings.FallbackOrder);
    }
}
