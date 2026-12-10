using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions.Arguments;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class WebToolArgumentsTests
{
    [Theory]
    [InlineData("", WebToolArguments.Action.Show)]
    [InlineData("on", WebToolArguments.Action.On)]
    [InlineData("OFF", WebToolArguments.Action.Off)]
    [InlineData("provider", WebToolArguments.Action.Providers)]
    [InlineData("fallback on", WebToolArguments.Action.FallbackOn)]
    [InlineData("fallback off", WebToolArguments.Action.FallbackOff)]
    public void TryParse_AcceptsTheSimpleForms(string argument, WebToolArguments.Action expected)
    {
        Assert.True(WebToolArguments.TryParse(argument, out var action, out _, out _));
        Assert.Equal(expected, action);
    }

    [Fact]
    public void TryParse_ReadsAProviderName()
    {
        Assert.True(WebToolArguments.TryParse("provider Exa", out var action, out var names, out _));

        Assert.Equal(WebToolArguments.Action.Provider, action);
        Assert.Equal(["exa"], names);
    }

    [Theory]
    [InlineData("fallback order exa tavily")]
    [InlineData("fallback order exa,tavily")]
    [InlineData("fallback order exa, tavily")]
    public void TryParse_ReadsAFallbackOrderSeparatedBySpacesOrCommas(string argument)
    {
        Assert.True(WebToolArguments.TryParse(argument, out var action, out var names, out _));

        Assert.Equal(WebToolArguments.Action.FallbackOrder, action);
        Assert.Equal(["exa", "tavily"], names);
    }

    [Theory]
    [InlineData("on now")]
    [InlineData("provider a b")]
    [InlineData("provider exa,tavily")]
    [InlineData("provider exa,")]
    [InlineData("fallback")]
    [InlineData("fallback maybe")]
    [InlineData("fallback order")]
    [InlineData("provider bad/name")]
    [InlineData("key abc")]
    public void TryParse_RejectsEverythingElse(string argument)
    {
        Assert.False(WebToolArguments.TryParse(argument, out _, out _, out var error));
        Assert.Equal(WebToolArguments.Usage, error);
    }

    [Fact]
    public void Format_ShowsTheEffectiveChoices()
    {
        var settings = new WebToolSettings(true, "exa", true, ["tavily"]);

        var text = WebToolArguments.Format(settings, ["exa", "tavily"]);

        Assert.Equal(
            "Web tools  on\nProvider  exa\nFallback  on, order tavily\nAvailable  exa, tavily",
            text);
    }

    [Fact]
    public void Format_NamesTheFirstBackendWhenNoneIsSelected()
    {
        var text = WebToolArguments.Format(WebToolSettings.Default, ["exa", "tavily"]);

        Assert.Contains("Provider  exa", text, StringComparison.Ordinal);
        Assert.Contains("Fallback  off, order every other provider", text, StringComparison.Ordinal);
    }
}
