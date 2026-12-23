using System.Net;
using System.Text.Json;

using Xunit;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Server.Tests.Support;

namespace CrystalCode.Server.Tests;

public sealed class ServerAgentDefaultModelTests
{
    private const string SwitchId = "agent_default_model_enabled";
    private const string ModelId = "agent_default_model";
    private const string TunedModel = "side/tuned child";

    [Fact]
    public async Task Options_ExposeIndependentSelectionAndPersistTuningWhileDisabled()
    {
        await using var fixture = await StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        var initial = await fixture.GetAsync(fixture.Http, "/options");
        Assert.True(Option(initial, SwitchId).GetProperty("switch").GetBoolean());
        Assert.Equal("off", Current(initial, SwitchId));
        Assert.Equal("unset", Current(initial, ModelId));
        Assert.DoesNotContain(initial.GetProperty("options").EnumerateArray(), item =>
            item.GetProperty("id").GetString() == "agent_default_thinking");

        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var selected = await PutAsync(ModelId, TunedModel);
        Assert.False(selected.GetProperty("pending").GetBoolean());
        Assert.Equal(TunedModel, Current(selected, ModelId));
        Assert.Equal("off", Current(selected, SwitchId));
        var update = await events.WaitForAsync("options.changed", message =>
            Current(message.GetProperty("data"), ModelId) == TunedModel);
        Assert.Equal("off", Current(update.GetProperty("data"), SwitchId));
        var thinking = Option(selected, "agent_default_thinking").GetProperty("values").EnumerateArray();
        Assert.DoesNotContain(thinking, item => item.GetProperty("value").GetString() == "session");
        Assert.Equal("8192", Current(selected, "agent_default_context"));
        Assert.Equal("high", Current(await PutAsync("agent_default_thinking", "high"), "agent_default_thinking"));
        Assert.Equal("16384", Current(await PutAsync("agent_default_context", "16384"), "agent_default_context"));
        Assert.Equal("priority", Current(await PutAsync("agent_default_tier", "priority"), "agent_default_tier"));
        Assert.Equal("fast", Current(await PutAsync("agent_default_speed", "fast"), "agent_default_speed"));

        var enabled = await PutAsync(SwitchId, true);
        Assert.Equal("on", Current(enabled, SwitchId));
        Assert.Equal("off", Current(enabled, "agents"));
        var disabled = await PutAsync(SwitchId, false);
        Assert.Equal("off", Current(disabled, SwitchId));
        Assert.Equal(TunedModel, Current(disabled, ModelId));
        Assert.Equal("fast", Current(disabled, "agent_default_speed"));
        Assert.Equal("unset", Current(await PutAsync("agent_default_speed", "unset"), "agent_default_speed"));

        var saved = new DiskSettingsStore(new CrystalHome(fixture.Home)).Load().Agents;
        Assert.False(saved.DefaultModelEnabled);
        Assert.NotNull(saved.DefaultModel);
        Assert.Equal(TunedModel, saved.DefaultModel.Provider + "/" + saved.DefaultModel.Model);
        Assert.Equal("high", saved.DefaultModel.Thinking);
        Assert.Equal(16_384, saved.DefaultModel.Context);
        Assert.Equal("priority", saved.DefaultModel.Tier);
        Assert.Null(saved.DefaultModel.Speed);

        async Task<JsonElement> PutAsync(string id, object value) =>
            await ServerFixture.ReadJsonAsync(await fixture.Http.PutAsync("/options/" + id, ServerFixture.Body(new { value })));
    }

    [Fact]
    public async Task Options_RejectUnofferedValuesAndRequireIdleAdminWrites()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await StartAsync(model);
        await fixture.WaitReadyAsync();
        var operatorToken = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "operate" });
        using var client = fixture.Client("operator", operatorToken.GetProperty("token").GetString());
        var observerToken = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "observe" });
        using var observer = fixture.Client("observer", observerToken.GetProperty("token").GetString());

        Assert.Equal("off", Current(await fixture.GetAsync(observer, "/options"), SwitchId));
        using var forbidden = await client.PutAsync("/options/" + ModelId, ServerFixture.Body(new { value = TunedModel }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var invalid = await fixture.Http.PutAsync("/options/" + ModelId, ServerFixture.Body(new { value = "unset" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var noModel = await fixture.Http.PutAsync("/options/" + SwitchId, ServerFixture.Body(new { value = true }));
        Assert.Equal(HttpStatusCode.Conflict, noModel.StatusCode);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "hold this turn" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        using var busy = await fixture.Http.PutAsync("/options/" + ModelId, ServerFixture.Body(new { value = TunedModel }));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("cannot change during a turn", await busy.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("unset", Current(await fixture.GetAsync(fixture.Http, "/options"), ModelId));
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
    }

    private static Task<ServerFixture> StartAsync(ScriptedModel model) => ServerFixture.StartAsync(model,
        prepare: static (home, _) => File.WriteAllText(home.ProvidersPath, """
            {"side":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{
                "tuned child":{"contextWindow":16384,"contextWindows":[8192,16384],"thinking":true,"thinkingEfforts":["high"],
                    "serviceTiers":["priority"],"speeds":["fast"]}
            }}}
            """));

    private static JsonElement Option(JsonElement result, string id) => result.GetProperty("options").EnumerateArray()
        .Single(option => option.GetProperty("id").GetString() == id);

    private static string? Current(JsonElement result, string id) => Option(result, id).GetProperty("current").GetString();
}
