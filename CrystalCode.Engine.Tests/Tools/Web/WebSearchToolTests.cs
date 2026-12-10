using Crystal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Web;
using CrystalCode.Plugins.Search;
using CrystalCode.Plugins.Search.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Web;

public sealed class WebSearchToolTests
{
    private const string Call = """{"query":"crystal"}""";

    [Fact]
    public void Definition_OffersOnlyProviderNeutralArguments()
    {
        var tool = Create([new FakeWebSearchBackend("alpha")], WebToolSettings.Default);

        var input = Assert.IsType<JsonToolInput>(tool.Definition.Input);
        var names = input.Schema.GetProperty("properties").EnumerateObject().Select(static p => p.Name);
        Assert.Equal(["query", "numResults", "effort", "maxCharacters"], names);
        Assert.False(input.Schema.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task Invoke_UsesTheFirstBackendByDefault()
    {
        var first = new FakeWebSearchBackend("alpha");
        var second = new FakeWebSearchBackend("beta");
        var tool = Create([first, second], WebToolSettings.Default);

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("alpha result", output.Text);
        Assert.Equal(0, second.Calls);
    }

    [Fact]
    public async Task Invoke_UsesTheSelectedBackend()
    {
        var first = new FakeWebSearchBackend("alpha");
        var second = new FakeWebSearchBackend("beta");
        var tool = Create([first, second], new WebToolSettings(provider: "beta"));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal("beta result", output.Text);
        Assert.Equal(0, first.Calls);
    }

    [Theory]
    [InlineData("livecrawl")]
    [InlineData("contextMaxCharacters")]
    [InlineData("search_queries")]
    [InlineData("search_depth")]
    [InlineData("include_published_date")]
    [InlineData("search_type")]
    [InlineData("freshness")]
    [InlineData("highlights")]
    public async Task Invoke_RejectsAProviderSpecificArgument(string field)
    {
        var backend = new FakeWebSearchBackend("alpha");
        var tool = Create([backend], WebToolSettings.Default);

        var output = await tool.InvokeAsync(Invoke($$"""{"query":"x","{{field}}":"value"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Contains("only query, numResults, effort, and maxCharacters", output.Text, StringComparison.Ordinal);
        Assert.Equal(0, backend.Calls);
    }

    [Fact]
    public async Task Invoke_WithoutFallback_ReportsTheFailureAndTriesNoOtherBackend()
    {
        var first = new FakeWebSearchBackend("alpha", failure: new PluginSearchException("down", canFallBack: true));
        var second = new FakeWebSearchBackend("beta");
        var tool = Create([first, second], new WebToolSettings(fallback: false));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("ALPHA: down", output.Text);
        Assert.Equal(0, second.Calls);
    }

    [Fact]
    public async Task Invoke_WithFallback_UsesTheNextBackendAndSaysSo()
    {
        var first = new FakeWebSearchBackend("alpha", failure: new PluginSearchException("down", canFallBack: true));
        var second = new FakeWebSearchBackend("beta");
        var tool = Create([first, second], new WebToolSettings(fallback: true));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.StartsWith("Provider: beta (fallback after alpha failed)", output.Text, StringComparison.Ordinal);
        Assert.EndsWith("beta result", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invoke_WithFallback_DoesNotFallBackOnARejectedRequest()
    {
        var first = new FakeWebSearchBackend("alpha", failure: new PluginSearchException("bad request"));
        var second = new FakeWebSearchBackend("beta");
        var tool = Create([first, second], new WebToolSettings(fallback: true));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal(0, second.Calls);
    }

    [Fact]
    public async Task Invoke_WithFallback_FollowsTheConfiguredOrder()
    {
        var first = new FakeWebSearchBackend("alpha", failure: new PluginSearchException("down", canFallBack: true));
        var second = new FakeWebSearchBackend("beta");
        var third = new FakeWebSearchBackend("gamma");
        var tool = Create(
            [first, second, third],
            new WebToolSettings(fallback: true, fallbackOrder: ["gamma", "beta"]));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Contains("gamma", output.Text, StringComparison.Ordinal);
        Assert.Equal(0, second.Calls);
    }

    [Fact]
    public async Task Invoke_WithFallback_SkipsABackendThatNeedsAMissingKey()
    {
        var first = new FakeWebSearchBackend("alpha", failure: new PluginSearchException("down", canFallBack: true));
        var keyed = new FakeWebSearchBackend("beta", requiresKey: true);
        var last = new FakeWebSearchBackend("gamma");
        var tool = Create([first, keyed, last], new WebToolSettings(fallback: true));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(0, keyed.Calls);
        Assert.Contains("gamma result", output.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WithAMissingPrimaryKey_FailsWithoutCallingAnyBackend(bool fallback)
    {
        var keyed = new FakeWebSearchBackend("alpha", requiresKey: true);
        var next = new FakeWebSearchBackend("beta");
        var tool = Create([keyed, next], new WebToolSettings(fallback: fallback));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("ALPHA: no API key is configured.", output.Text);
        Assert.Equal(0, keyed.Calls);
        Assert.Equal(0, next.Calls);
    }

    [Fact]
    public async Task Invoke_WithNoResults_ReturnsAnEmptyResultMessageWithoutFallingBack()
    {
        var first = new FakeWebSearchBackend("alpha", text: string.Empty);
        var next = new FakeWebSearchBackend("beta");
        var tool = Create([first, next], new WebToolSettings(fallback: true));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("No search results found. Please try a different query.", output.Text);
        Assert.Equal(0, next.Calls);
    }

    [Fact]
    public async Task Invoke_WithACharacterCap_TruncatesTheBackendText()
    {
        var backend = new FakeWebSearchBackend("alpha", text: "abcdefghijklmnopqrstuvwxyz");
        var tool = Create([backend], WebToolSettings.Default);

        var output = await tool.InvokeAsync(Invoke("""{"query":"crystal","maxCharacters":10}"""));

        Assert.Equal("abcdefghij\n[truncated to 10 characters]", output.Text);
    }

    [Fact]
    public async Task Invoke_PassesTheKeyToTheBackendAndKeepsItOutOfTheResult()
    {
        var keyed = new FakeWebSearchBackend("alpha", requiresKey: true);
        var tool = new WebSearchTool([keyed], WebToolSettings.Default, _ => "sk-secret");

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal("sk-secret", keyed.LastKey);
        Assert.DoesNotContain("sk-secret", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invoke_WithAnUnknownSelectedProvider_Fails()
    {
        var tool = Create([new FakeWebSearchBackend("alpha")], new WebToolSettings(provider: "missing"));

        var output = await tool.InvokeAsync(Invoke(Call));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Contains("'missing' is not available", output.Text, StringComparison.Ordinal);
    }

    private static WebSearchTool Create(IReadOnlyList<IPluginSearchBackend> backends, WebToolSettings settings) =>
        new(backends, settings, _ => null);

    private static ToolCall Invoke(string json) => new("1", WebSearchTool.ToolName, json, ToolInputKind.Json);
}
