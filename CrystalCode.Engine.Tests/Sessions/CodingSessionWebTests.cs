using System.Text.Json;

using Crystal.Chat;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Tools.Web;
using CrystalCode.Engine.Tools.Web;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CodingSessionWebTests
{
    private static HeadlessSession Create(IStreamingChatClient client) =>
        new(client, configurePlugins: static plugins =>
            plugins.Add(new FakeWebSearchPlugin(new FakeWebSearchBackend("alpha"), new FakeWebSearchBackend("beta"))));

    [Fact]
    public async Task Start_OffersTheWebToolsInPlanAndWork()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/tools", CancellationToken.None);

        var listed = headless.Observer.Events.OfType<ToolsListed>().Last().Report;
        Assert.Contains(listed.Plan, tool => tool.Name == WebSearchTool.ToolName);
        Assert.Contains(listed.Plan, tool => tool.Name == WebFetchTool.ToolName);
        Assert.Contains(listed.Work, tool => tool.Name == WebSearchTool.ToolName);
        Assert.Contains(listed.Work, tool => tool.Name == WebFetchTool.ToolName);
    }

    [Fact]
    public async Task Off_RemovesTheWebToolsAndPersists()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/web off", CancellationToken.None);
        await headless.Session.SubmitAsync("/tools", CancellationToken.None);

        var listed = headless.Observer.Events.OfType<ToolsListed>().Last().Report;
        Assert.DoesNotContain(listed.Work, tool => tool.Name == WebSearchTool.ToolName);
        Assert.DoesNotContain(listed.Work, tool => tool.Name == WebFetchTool.ToolName);
        using var saved = JsonDocument.Parse(File.ReadAllText(headless.Home.ConfigPath));
        Assert.False(saved.RootElement.GetProperty("webTools").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Provider_WithoutAName_ListsTheProvidersAndMarksTheSelectedOne()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("/web provider beta", CancellationToken.None);

        await headless.Session.SubmitAsync("/web provider", CancellationToken.None);

        var document = headless.Observer.Events.OfType<DocumentWritten>().Last().Document;
        var table = Assert.Single(document.Blocks, block => block.Kind == "table");
        Assert.Equal(["alpha", "beta"], table.Rows.Select(row => row[0]));
        Assert.Equal("Selected", table.Rows.Single(row => row[0] == "beta")[2]);
        Assert.Equal("", table.Rows.Single(row => row[0] == "alpha")[2]);
    }

    [Fact]
    public async Task Provider_SelectionPersistsAndRejectsAnUnknownName()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/web provider beta", CancellationToken.None);
        await headless.Session.SubmitAsync("/web provider nope", CancellationToken.None);

        using var saved = JsonDocument.Parse(File.ReadAllText(headless.Home.ConfigPath));
        Assert.Equal("beta", saved.RootElement.GetProperty("webTools").GetProperty("provider").GetString());
        Assert.Contains(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text.Contains("Unknown web search provider 'nope'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fallback_OnAndOrderPersist()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/web fallback on", CancellationToken.None);
        await headless.Session.SubmitAsync("/web fallback order beta alpha", CancellationToken.None);

        using var saved = JsonDocument.Parse(File.ReadAllText(headless.Home.ConfigPath));
        var web = saved.RootElement.GetProperty("webTools");
        Assert.True(web.GetProperty("fallback").GetBoolean());
        Assert.Equal(["beta", "alpha"], web.GetProperty("fallbackOrder").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Change_DuringATurnWaitsForTheNextTurn()
    {
        var client = new BlockingStreamingClient();
        using var headless = Create(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("hi", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        await headless.Session.SubmitAsync("/web off", CancellationToken.None);
        await headless.Session.SubmitAsync("/web provider beta", CancellationToken.None);

        var pending = headless.Session.PendingSettings.WebTools;
        Assert.NotNull(pending);
        Assert.False(pending.Enabled);
        Assert.Equal("beta", pending.Provider);
        Assert.False(File.Exists(headless.Home.ConfigPath)
            && File.ReadAllText(headless.Home.ConfigPath).Contains("webTools", StringComparison.Ordinal));

        headless.Session.TryInterrupt();
        await headless.Session.CompleteTurnAsync(CancellationToken.None);

        Assert.Null(headless.Session.PendingSettings.WebTools);
        using var saved = JsonDocument.Parse(File.ReadAllText(headless.Home.ConfigPath));
        var web = saved.RootElement.GetProperty("webTools");
        Assert.False(web.GetProperty("enabled").GetBoolean());
        Assert.Equal("beta", web.GetProperty("provider").GetString());
    }

    [Fact]
    public async Task Show_DuringATurnReportsWithoutChangingAnything()
    {
        var client = new BlockingStreamingClient();
        using var headless = Create(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("hi", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        await headless.Session.SubmitAsync("/web", CancellationToken.None);

        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text.StartsWith("Web tools  on", StringComparison.Ordinal));
        Assert.Null(headless.Session.PendingSettings.WebTools);
        headless.Session.TryInterrupt();
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task InvalidArguments_AreRefusedWithTheUsage()
    {
        using var headless = Create(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/web key sk-secret", CancellationToken.None);

        var error = headless.Observer.Events.OfType<ErrorWritten>().Last();
        Assert.Contains("Web command must be", error.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-secret", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutABackend_TheWebSearchToolIsNotOffered()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/tools", CancellationToken.None);

        var listed = headless.Observer.Events.OfType<ToolsListed>().Last().Report;
        Assert.DoesNotContain(listed.Work, tool => tool.Name == WebSearchTool.ToolName);
        Assert.Contains(listed.Work, tool => tool.Name == WebFetchTool.ToolName);
    }

    [Fact]
    public async Task EachSessionUsesItsOwnBackends()
    {
        using var first = Create(new ScriptedStreamingClient());
        using var second = new HeadlessSession(new ScriptedStreamingClient());
        await first.Session.StartAsync(CancellationToken.None);
        await second.Session.StartAsync(CancellationToken.None);

        await first.Session.SubmitAsync("/web provider beta", CancellationToken.None);
        await second.Session.SubmitAsync("/web provider beta", CancellationToken.None);

        Assert.DoesNotContain(
            first.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text.Contains("Unknown web search provider", StringComparison.Ordinal));
        Assert.Contains(
            second.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text.Contains("Unknown web search provider", StringComparison.Ordinal));
    }
}
