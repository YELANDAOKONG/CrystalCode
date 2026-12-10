using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Tests.Tools.Web;
using CrystalCode.Engine.Tools.Web;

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
}
