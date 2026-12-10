using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Tests.Tools.Web;
using CrystalCode.Engine.Tools.Web;
using CrystalCode.Searching;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class NativeWebSearchTests
{
    [Fact]
    public async Task Search_UsesTheBuiltInBackendWithPluginDiscoveryOff()
    {
        var backend = new FakeWebSearchBackend("native", text: "Result from the host");
        var shadow = new FakeWebSearchBackend("native", text: "Result from a plugin");
        var client = new ScriptedStreamingClient(
            [
                JsonChatToolCallDelta(0, 0, "search", WebSearchTool.ToolName, """{"query":"example"}"""),
                new ChatCandidateCompleted(0, FinishReason.ToolCalls)
            ],
            [new ChatCandidateCompleted(0, FinishReason.Stop)]);
        using var headless = new HeadlessSession(
            client,
            configurePlugins: registry => registry.Add(new FakeWebSearchPlugin(shadow)),
            builtInSearchBackends: [backend]);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("/plugins off", CancellationToken.None);
        await headless.RunTurnAsync("Search for an example.");

        var batch = Assert.Single(headless.Observer.Events.OfType<ToolResultsReceived>());
        Assert.Equal("Result from the host", Assert.Single(batch.Results).Text);
        Assert.Equal(1, backend.Calls);
        Assert.Equal(0, shadow.Calls);
    }

    [Theory]
    [InlineData(false, "beta", "gamma")]
    [InlineData(true, "gamma", "beta")]
    public async Task Search_WithFallback_UsesTheOrderShownByTheProviderReport(
        bool customOrder,
        string firstFallback,
        string secondFallback)
    {
        var primary = new FakeWebSearchBackend("alpha", failure: new SearchException("down", canFallBack: true));
        var beta = new FakeWebSearchBackend("beta");
        var gamma = new FakeWebSearchBackend("gamma");
        var client = new ScriptedStreamingClient(
            [
                JsonChatToolCallDelta(0, 0, "search", WebSearchTool.ToolName, """{"query":"example"}"""),
                new ChatCandidateCompleted(0, FinishReason.ToolCalls)
            ],
            [new ChatCandidateCompleted(0, FinishReason.Stop)]);
        var settings = HeadlessSession.ScriptedSettings().WithWebTools(new WebToolSettings(
            fallback: true,
            fallbackOrder: customOrder ? ["alpha", "removed", "gamma", "beta"] : []));
        using var headless = new HeadlessSession(client, settings: settings, builtInSearchBackends: [primary, beta, gamma]);
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/web provider", CancellationToken.None);
        var document = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document;
        var table = Assert.Single(document.Blocks, block => block.Kind == "table");
        var ranks = table.Rows.ToDictionary(row => row[0], row => row[3]);
        Assert.Equal("-", ranks[primary.Name]);
        Assert.Equal("1", ranks[firstFallback]);
        Assert.Equal("2", ranks[secondFallback]);

        await headless.RunTurnAsync("Search for an example.");

        var batch = Assert.Single(headless.Observer.Events.OfType<ToolResultsReceived>());
        Assert.StartsWith($"Provider: {firstFallback} (fallback after {primary.Name} failed)", Assert.Single(batch.Results).Text);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, beta.Calls + gamma.Calls);
    }
}
