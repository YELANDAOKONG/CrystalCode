using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class PendingWebTextTests
{
    [Theory]
    [InlineData(true, null, false, "", "On")]
    [InlineData(false, null, false, "", "Off")]
    [InlineData(true, "exa", false, "", "On, exa")]
    [InlineData(true, null, true, "", "On, fallback")]
    [InlineData(true, "exa", true, "tavily,jina", "On, exa, fallback tavily>jina")]
    public void Rows_ShowEveryPendingWebChoice(
        bool enabled,
        string? provider,
        bool fallback,
        string order,
        string expected)
    {
        var names = order.Length == 0 ? [] : order.Split(',');
        var pending = new SessionPendingSettings(WebTools: new PendingWebTools(enabled, provider, fallback, names));

        var row = Assert.Single(PendingSettingsText.Rows(pending));

        Assert.Equal(("Web", expected), row);
    }
}
