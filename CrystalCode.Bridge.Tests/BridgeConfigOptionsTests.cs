using System.Text.Json;

using CrystalCode.Bridge.Tests.Support;
using CrystalCode.Engine.Configuration;

using Xunit;

namespace CrystalCode.Bridge.Tests;

/// <summary>Which session options a client sees as config options.</summary>
public sealed class BridgeConfigOptionsTests
{
    private static readonly string[] BuiltIn = ["mode", "model", "thinking", "approval", "agents"];

    [Fact]
    public async Task Estimator_ExtensionsAndConfigOptionShareTheSavedChoice()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false),
            options: options => options with { TokenEstimator = "adaptive" }, configOptions: ["token_estimator"]);
        var sessionId = await fixture.OpenAsync();
        var catalog = await fixture.RequestAsync("_crystal/estimators/list", new { sessionId });
        Assert.True(catalog.GetProperty("result").GetProperty("estimators").GetArrayLength() >= 5);
        var saved = await fixture.RequestAsync("_crystal/estimator/set", new { sessionId, type = "provider" });
        Assert.True(saved.GetProperty("result").GetProperty("restartRequired").GetBoolean());
        var updated = await fixture.RequestAsync("session/set_config_option",
            new { sessionId, configId = "token_estimator", value = "heuristic" });
        var option = Assert.Single(updated.GetProperty("result").GetProperty("configOptions").EnumerateArray());
        Assert.Equal("heuristic", option.GetProperty("currentValue").GetString());
        var info = (await fixture.RequestAsync("_crystal/estimator/get", new { sessionId })).GetProperty("result");
        Assert.Equal("adaptive", info.GetProperty("active").GetProperty("name").GetString());
        Assert.Equal("heuristic", info.GetProperty("configured").GetProperty("name").GetString());
        var estimate = await fixture.RequestAsync("_crystal/estimator/estimate",
            new { sessionId, text = "abcdefghij", estimator = new { type = "builtin", name = "classic" } });
        Assert.Equal(3, estimate.GetProperty("result").GetProperty("tokens").GetInt32());
        var stats = await fixture.RequestAsync("_crystal/estimator/statistics", new { sessionId });
        Assert.Equal(0, stats.GetProperty("result").GetProperty("samples").GetInt32());
        var reset = await fixture.RequestAsync("_crystal/estimator/reset", new { sessionId });
        Assert.True(reset.GetProperty("result").GetProperty("supported").GetBoolean());
        var invalid = await fixture.RequestAsync("_crystal/estimator/estimate", new { sessionId, text = 3 });
        Assert.Equal(-32602, invalid.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task ByDefault_OnlyTheBuiltInOptionsAreOffered()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var created = await fixture.RequestAsync("session/new", New(fixture));

        var ids = Ids(created.GetProperty("result").GetProperty("configOptions"));
        Assert.Equal(BuiltIn, ids);
        Assert.True(created.GetProperty("result").TryGetProperty("modes", out _));
    }

    [Fact]
    public async Task AllOptions_OffersTheWholeCatalog()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            configOptions: BridgeHostSettings.AvailableOptions);
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var created = await fixture.RequestAsync("session/new", New(fixture));

        var ids = Ids(created.GetProperty("result").GetProperty("configOptions"));
        Assert.Contains("approval_model", ids);
        Assert.Contains("extended_approval", ids);
        Assert.Contains("prompt_set", ids);
        Assert.Contains("micro_compaction", ids);
        Assert.Contains("estimated_tokens", ids);
        Assert.Contains("pursue_model", ids);
        Assert.Contains("pursue_compaction_model", ids);
    }

    [Fact]
    public async Task Pursue_CustomOptionsPublishChangesAndSupportReturningToSessionSettings()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false),
            prepare: static (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """{"side":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"tuned":{"contextWindow":8192,"serviceTiers":["priority"]}}}}"""),
            configOptions: ["pursue_model", "pursue_tier", "pursue_compaction_model", "pursue_compaction_tier"]);
        var sessionId = await fixture.OpenAsync();
        await SetAsync("pursue_model", "side/tuned");
        var tier = await SetAsync("pursue_tier", "priority");
        Assert.Equal("priority", tier.GetProperty("result").GetProperty("configOptions").EnumerateArray()
            .Single(option => option.GetProperty("id").GetString() == "pursue_tier").GetProperty("currentValue").GetString());
        await fixture.WaitForUpdateAsync("config_option_update", update => update.GetProperty("configOptions").EnumerateArray()
            .Any(option => option.GetProperty("id").GetString() == "pursue_tier" && option.GetProperty("currentValue").GetString() == "priority"));
        await SetAsync("pursue_compaction_model", "side/tuned");
        await SetAsync("pursue_compaction_tier", "priority");
        await SetAsync("pursue_model", "session");
        var reset = await SetAsync("pursue_compaction_model", "session");
        Assert.DoesNotContain("pursue_tier", Ids(reset.GetProperty("result").GetProperty("configOptions")));
        var configuration = (await fixture.RequestAsync("_crystal/pursue/configuration", new { sessionId }))
            .GetProperty("result").GetProperty("configuration");
        Assert.True(configuration.GetProperty("model").GetProperty("usesSessionModel").GetBoolean());
        Assert.True(configuration.GetProperty("compaction").GetProperty("usesSessionSetting").GetBoolean());

        async Task<JsonElement> SetAsync(string configId, string value)
        {
            var result = await fixture.RequestAsync("session/set_config_option", new { sessionId, configId, value });
            Assert.True(result.TryGetProperty("result", out _), result.GetRawText());
            return result;
        }
    }

    [Fact]
    public async Task AChosenList_KeepsTheCatalogOrderNotTheListOrder()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            configOptions: ["estimated_tokens", "model"]);
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var created = await fixture.RequestAsync("session/new", New(fixture));

        Assert.Equal(
            ["model", "estimated_tokens"],
            Ids(created.GetProperty("result").GetProperty("configOptions")));
    }

    [Fact]
    public async Task NativeTools_UsesTheProviderSwitch()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false), configOptions: ["native_tools"]);
        var sessionId = await fixture.OpenAsync();
        foreach (var value in new[] { "off", "on" })
        {
            var reply = await fixture.RequestAsync("session/set_config_option",
                new { sessionId, configId = "native_tools", value });
            var option = Assert.Single(reply.GetProperty("result").GetProperty("configOptions").EnumerateArray());
            Assert.Equal(value, option.GetProperty("currentValue").GetString());
        }
    }

    [Fact]
    public async Task WithoutMode_TheLegacyModesFieldIsOmitted()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            configOptions: ["model", "approval"]);
        await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var created = await fixture.RequestAsync("session/new", New(fixture));

        Assert.False(created.GetProperty("result").TryGetProperty("modes", out _));
    }

    [Fact]
    public async Task AHiddenOption_CannotBeSetThroughAcp()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync();

        var hidden = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "estimated_tokens", value = "on" });

        Assert.Equal(-32602, hidden.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task AHiddenModeSwitch_IsRefusedByTheLegacySetMode()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            configOptions: ["model"]);
        var id = await fixture.OpenAsync();

        var refused = await fixture.RequestAsync("session/set_mode", new { sessionId = id, modeId = "plan" });

        Assert.Equal(-32602, refused.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task AHiddenOptionStaysAvailableAsASlashCommand()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync();

        var prompt = await fixture.RequestAsync(
            "session/prompt",
            new { sessionId = id, prompt = new[] { new { type = "text", text = "/tokens on" } } });

        Assert.True(prompt.TryGetProperty("result", out _));
        var config = File.ReadAllText(Path.Combine(fixture.Home, "config.json")).Replace(" ", string.Empty);
        Assert.Contains("\"estimatedTokens\":true", config, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetConfigOption_ReturnsOnlyTheOfferedOptions()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync();

        var set = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "approval", value = "edit" });

        Assert.Equal(BuiltIn, Ids(set.GetProperty("result").GetProperty("configOptions")));
    }

    [Fact]
    public async Task ConfigOptionUpdates_AreFilteredLikeTheResponses()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "approval", value = "edit" });
        var update = await fixture.WaitForUpdateAsync(
            "config_option_update",
            static update => update.GetProperty("configOptions").EnumerateArray().Any(
                static option => option.GetProperty("id").GetString() == "approval"
                    && option.GetProperty("currentValue").GetString() == "edit"));

        Assert.Equal(
            BuiltIn,
            Ids(update.GetProperty("params").GetProperty("update").GetProperty("configOptions")));
    }

    [Fact]
    public async Task SideModelTuning_IsOfferedAndSetThroughAcpAndShownInChrome()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """{"side":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"tuned":{"contextWindow":8192,"imageInput":true,"serviceTiers":["flex","priority"],"speeds":["fast"]}}}}"""),
            configOptions: ["compaction_model_enabled", "compaction_model", "compaction_tier", "compaction_speed"]);
        var id = await fixture.OpenAsync();

        var model = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "compaction_model", value = "side/tuned" });
        var options = model.GetProperty("result").GetProperty("configOptions");
        Assert.Equal(["compaction_model_enabled", "compaction_model", "compaction_tier", "compaction_speed"], Ids(options));
        Assert.Equal("off", options[0].GetProperty("currentValue").GetString());
        Assert.Equal("side/tuned", options[1].GetProperty("currentValue").GetString());

        var enabled = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "compaction_model_enabled", value = "on" });
        Assert.Equal("on", enabled.GetProperty("result").GetProperty("configOptions")[0].GetProperty("currentValue").GetString());

        var tier = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "compaction_tier", value = "priority" });
        var tierOption = tier.GetProperty("result").GetProperty("configOptions").EnumerateArray()
            .Single(static option => option.GetProperty("id").GetString() == "compaction_tier");
        Assert.Equal("priority", tierOption.GetProperty("currentValue").GetString());
        Assert.Equal("_crystal_compaction", tierOption.GetProperty("category").GetString());

        var unset = await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "compaction_tier", value = "unset" });
        var unsetOption = unset.GetProperty("result").GetProperty("configOptions").EnumerateArray()
            .Single(static option => option.GetProperty("id").GetString() == "compaction_tier");
        Assert.Equal("unset", unsetOption.GetProperty("currentValue").GetString());

        await fixture.RequestAsync(
            "session/set_config_option",
            new { sessionId = id, configId = "compaction_tier", value = "priority" });

        var snapshot = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId = id })).GetProperty("result");
        var compaction = snapshot.GetProperty("chrome").GetProperty("compaction");
        Assert.Equal("side", compaction.GetProperty("provider").GetString());
        Assert.Equal("tuned", compaction.GetProperty("model").GetString());
        Assert.Equal("Tier Priority", compaction.GetProperty("serviceTier").GetString());
        Assert.Equal(string.Empty, compaction.GetProperty("speed").GetString());
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("chrome").GetProperty("image").ValueKind);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("chrome").GetProperty("audio").ValueKind);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("chrome").GetProperty("video").ValueKind);
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("chrome").GetProperty("document").ValueKind);

        var config = File.ReadAllText(Path.Combine(fixture.Home, "config.json")).Replace(" ", string.Empty);
        Assert.Contains("\"serviceTier\":\"priority\"", config, StringComparison.Ordinal);
    }

    private static object New(BridgeFixture fixture) =>
        new { cwd = fixture.Workspace, mcpServers = Array.Empty<object>() };

    private static string[] Ids(JsonElement options) =>
        [.. options.EnumerateArray().Select(static option => option.GetProperty("id").GetString()!)];
}
