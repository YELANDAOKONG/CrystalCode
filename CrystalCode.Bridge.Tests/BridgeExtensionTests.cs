using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Bridge.Tests.Support;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;

using Xunit;

namespace CrystalCode.Bridge.Tests;

/// <summary>Children, compaction, fork, and the <c>_crystal/*</c> extensions.</summary>
public sealed class BridgeExtensionTests
{
    private static readonly object Subagents = new { subagents = new { } };

    private static readonly object Notified = new { _meta = new { crystal = new { extensions = new { } } } };

    [Fact]
    public async Task Initialize_ListsEveryExtensionAndNotification()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));

        var response = await fixture.RequestAsync("initialize", new { protocolVersion = 1 });

        var crystal = response.GetProperty("result").GetProperty("agentCapabilities").GetProperty("_meta").GetProperty("crystal");
        var extensions = crystal.GetProperty("extensions").EnumerateArray().Select(static value => value.GetString()).ToArray();
        Assert.Contains("_crystal/snapshot", extensions);
        Assert.Contains("_crystal/session/fork", extensions);
        Assert.Contains("_crystal/tasks/logs", extensions);
        Assert.Contains("_crystal/session/set_category", extensions);
        Assert.Contains("_crystal/estimators/list", extensions);
        Assert.Contains("_crystal/estimator/get", extensions);
        Assert.Contains("_crystal/estimator/set", extensions);
        Assert.Contains("_crystal/estimator/estimate", extensions);
        Assert.Contains("_crystal/estimator/statistics", extensions);
        Assert.Contains("_crystal/estimator/reset", extensions);
        Assert.Contains("_crystal/bash/previews", extensions);
        Assert.Equal(43, extensions.Length);
        Assert.Contains("_crystal/queue", crystal.GetProperty("eventKinds").EnumerateArray().Select(static value => value.GetString()));
        Assert.Equal("rfd", crystal.GetProperty("fork").GetString());
        Assert.False(crystal.TryGetProperty("subagents", out _));
        Assert.False(response.GetProperty("result").GetProperty("agentCapabilities").GetProperty("sessionCapabilities").TryGetProperty("fork", out _));
    }

    [Fact]
    public async Task Snapshot_HasTheServerFields()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false, ScriptedModel.TextRound("snap")));
        var id = await fixture.OpenAsync();
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "hi" } } });

        var snapshot = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId = id })).GetProperty("result");

        foreach (var field in new[] { "chrome", "preferences", "commands", "promptHistory", "conversation", "live", "turnActive",
                     "activity", "queue", "todos", "statusFields", "usage", "cumulativeUsage", "cacheUsage", "contextWindow", "side", "children", "lastTurn" })
        {
            Assert.True(snapshot.TryGetProperty(field, out _), field);
        }

        Assert.Equal("completed", snapshot.GetProperty("lastTurn").GetProperty("reason").GetString());
        Assert.Contains(snapshot.GetProperty("conversation").EnumerateArray(), static item => item.GetProperty("text").GetString() == "snap");
    }

    [Fact]
    public async Task Pursue_LimitsAreValidatedAndPersistedWithoutAnObjective()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var sessionId = await fixture.OpenAsync();
        var initial = (await fixture.RequestAsync("_crystal/pursue/configuration", new { sessionId }))
            .GetProperty("result").GetProperty("configuration");
        Assert.Equal(1000, initial.GetProperty("limits").GetProperty("continuations").GetInt32());
        var changed = await fixture.RequestAsync("_crystal/pursue/limit", new { sessionId, name = "continuations", value = 7 });
        Assert.Equal(7, changed.GetProperty("result").GetProperty("configuration").GetProperty("limits").GetProperty("continuations").GetInt32());
        var unlimited = await fixture.RequestAsync("_crystal/pursue/limit", new { sessionId, name = "wait", value = (int?)null });
        Assert.Equal(JsonValueKind.Null, unlimited.GetProperty("result").GetProperty("configuration").GetProperty("limits").GetProperty("waitSeconds").ValueKind);
        foreach (var parameters in new object[]
                 { new { sessionId, name = "stalls", value = (int?)null }, new { sessionId, name = "wait", value = 0 },
                     new { sessionId, name = "unknown", value = 1 }, new { sessionId, name = "wait" },
                     new { sessionId, name = "wait", value = "unlimited" } })
        {
            var invalid = await fixture.RequestAsync("_crystal/pursue/limit", parameters);
            Assert.Equal(-32602, invalid.GetProperty("error").GetProperty("code").GetInt32());
        }

        using var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Home, "config.json")));
        Assert.Equal(7, stored.RootElement.GetProperty("pursueLimits").GetProperty("maximumContinuations").GetInt32());
        Assert.False(File.Exists(new CrystalHome(fixture.Home).PromptHistoryPath));
    }

    [Fact]
    public async Task Pursue_StatusIsReadableWithoutNoticesOrExtensions()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var sessionId = await fixture.OpenAsync();
        var result = await fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new[] { new { type = "text", text = "/pursue status" } }
        });
        Assert.True(result.TryGetProperty("result", out _));
        var document = Assert.Single(fixture.Updates(), update => update.TryGetProperty("_meta", out var meta)
            && meta.GetProperty("crystal").GetProperty("event").GetString() == "DocumentWritten");
        var text = document.GetProperty("content").GetProperty("text").GetString();
        Assert.Contains("No objective", text);
        Assert.Contains("7 days", text);
        Assert.Equal("agent_message_chunk", document.GetProperty("sessionUpdate").GetString());
    }

    [Fact]
    public async Task Pursue_LimitEditWhileWorkingIsRefused()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await BridgeFixture.StartAsync(model);
        var sessionId = await fixture.OpenAsync();
        var prompt = fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new[] { new { type = "text", text = "/pursue start work" } }
        });
        await model.Held.Task.WaitAsync(BridgeFixture.Wait);
        var refused = await fixture.RequestAsync("_crystal/pursue/limit", new { sessionId, name = "stalls", value = 2 });
        Assert.Equal(-32603, refused.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("command_refused", refused.GetProperty("error").GetProperty("data").GetProperty("crystal").GetProperty("kind").GetString());
        var unchanged = (await fixture.RequestAsync("_crystal/pursue/configuration", new { sessionId }))
            .GetProperty("result").GetProperty("configuration");
        Assert.Equal(10, unchanged.GetProperty("limits").GetProperty("stalls").GetInt32());
        await fixture.NotifyAsync("session/cancel", new { sessionId });
        await prompt;
    }

    [Fact]
    public async Task Pursue_ChecksRemainQueryableWithoutNotifications()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false,
            ScriptedModel.TextRound("Tests passed."),
            ScriptedModel.TextRound("""{"verdict":"done","reason":"Tests passed.","evidence":[2]}""")));
        var sessionId = await fixture.OpenAsync();
        await fixture.RequestAsync("session/prompt", new
        {
            sessionId,
            prompt = new[] { new { type = "text", text = "/pursue start fix tests" } }
        });
        var current = (await fixture.RequestAsync("_crystal/pursue/get", new { sessionId })).GetProperty("result");
        var latest = current.GetProperty("pursue").GetProperty("latestCheck");
        var id = latest.GetProperty("id").GetString();
        var page = (await fixture.RequestAsync("_crystal/pursue/checks", new { sessionId, limit = 1 })).GetProperty("result");
        Assert.Equal(id, page.GetProperty("checks")[0].GetProperty("id").GetString());
        var detail = (await fixture.RequestAsync("_crystal/pursue/check", new { sessionId, id })).GetProperty("result");
        Assert.Contains("Tests passed.", detail.GetProperty("check").GetProperty("evidenceContent")[0].GetProperty("text").GetString());
        var snapshot = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId })).GetProperty("result");
        Assert.Equal(id, snapshot.GetProperty("pursue").GetProperty("latestCheck").GetProperty("id").GetString());
        var invalid = await fixture.RequestAsync("_crystal/pursue/checks", new { sessionId, limit = 0 });
        Assert.Equal(-32602, invalid.GetProperty("error").GetProperty("code").GetInt32());
        var missing = await fixture.RequestAsync("_crystal/pursue/check", new { sessionId, id = "missing" });
        Assert.Equal(-32002, missing.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Extensions_NeedTheActiveSessionAndUnknownOnesAreMethodNotFound()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync();

        var other = await fixture.RequestAsync("_crystal/snapshot", new { sessionId = "nope" });
        var unknown = await fixture.RequestAsync("_crystal/nope", new { sessionId = id });

        Assert.Equal(-32002, other.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32601, unknown.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Notifications_NeedTheOptIn()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false, ScriptedModel.TextRound("plain")));
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "/todos" } } });
        var toggled = await fixture.RequestAsync("_crystal/mode/togglePlan", new { sessionId = id });

        Assert.Equal("plan", toggled.GetProperty("result").GetProperty("mode").GetString());
        lock (fixture.Lines)
        {
            Assert.DoesNotContain(fixture.Lines, static line => line.Contains("\"method\":\"_crystal/", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ModeVerboseDraftAndRecall_ReachTheEngine()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);

        var toggled = await fixture.RequestAsync("_crystal/mode/togglePlan", new { sessionId = id });
        var cycled = await fixture.RequestAsync("_crystal/mode/cycle", new { sessionId = id });
        var verbose = await fixture.RequestAsync("_crystal/verbose", new { sessionId = id, target = "tools", enabled = false });
        var badVerbose = await fixture.RequestAsync("_crystal/verbose", new { sessionId = id, target = "nope", enabled = true });
        var draft = await fixture.RequestAsync("_crystal/draft", new { sessionId = id, content = new[] { new { type = "text", text = "typing" } } });
        var recall = await fixture.RequestAsync("_crystal/recall", new { sessionId = id });

        Assert.Equal("plan", toggled.GetProperty("result").GetProperty("mode").GetString());
        Assert.Equal("work", cycled.GetProperty("result").GetProperty("mode").GetString());
        Assert.False(verbose.GetProperty("result").GetProperty("enabled").GetBoolean());
        Assert.Equal(-32602, badVerbose.GetProperty("error").GetProperty("code").GetInt32());
        Assert.True(draft.TryGetProperty("result", out _));
        Assert.False(recall.GetProperty("result").GetProperty("recalled").GetBoolean());
        await fixture.WaitForAsync(static message => Method(message) == "_crystal/preferences");
    }

    [Fact]
    public async Task TopicNaming_SendsItsActivityToAnOptedInClient()
    {
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false, ScriptedModel.TextRound("done"), ScriptedModel.TextRound("Tidy the build")),
            options: static options => options with { Topic = "on" });
        var id = await fixture.OpenAsync(Notified);

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "clean the build" } } });

        await fixture.WaitForAsync(static message => Method(message) == "_crystal/activity"
            && message.GetProperty("params").GetProperty("activity").GetString() == "naming_topic");
        await fixture.WaitForAsync(static message => Method(message) == "_crystal/activity"
            && message.GetProperty("params").GetProperty("activity").GetString() == "idle");
        var snapshot = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId = id })).GetProperty("result");
        Assert.Equal("Tidy the build", snapshot.GetProperty("chrome").GetProperty("topic").GetString());
        Assert.Equal("idle", snapshot.GetProperty("activity").GetString());
    }

    [Fact]
    public async Task LargeDocumentLink_ReportsUploadingToAnOptedInClient()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vision = new VisionModel
        {
            MaximumUploadBytes = 50_000_000,
            BeforeFirstResponse = token => release.Task.WaitAsync(token)
        };
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: static launch => launch with { Provider = "seen", Model = "files" },
            prepare: static (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """{"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"files":{"contextWindow":8192,"fileInput":true}}}}"""));
        var path = Path.Combine(fixture.Workspace, "large.pdf");
        using (var file = File.Create(path))
        {
            file.Write("%PDF-1.7"u8);
            file.SetLength(ResourceKinds.MaximumAttachmentBytes + 1L);
        }

        var id = await fixture.OpenAsync(Notified);
        var (_, running) = await fixture.StartRequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new[] { new { type = "resource_link", uri = new Uri(path).AbsoluteUri, name = "large.pdf", mimeType = "application/pdf" } }
        });
        try
        {
            await fixture.WaitForAsync(static message => Method(message) == "_crystal/activity"
                && message.GetProperty("params").GetProperty("activity").GetString() == "uploading");
        }
        finally
        {
            release.TrySetResult();
        }

        await fixture.WaitForAsync(static message => Method(message) == "_crystal/activity"
            && message.GetProperty("params").GetProperty("activity").GetString() == "waiting_for_model");
        Assert.Equal("end_turn", (await running.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        var attached = Assert.Single(Assert.Single(vision.Requests).Items.OfType<MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<FileContent>());
        Assert.Equal(ResourceKinds.MaximumAttachmentBytes + 1L, attached.File.Source.Length);
    }

    [Fact]
    public async Task Images_AttachAndGetBack()
    {
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = new VisionModel() },
            options: static launch => launch with { Provider = "seen", Model = "eyes" },
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """{"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"eyes":{"contextWindow":8192,"imageInput":true}}}}"""));
        var id = await fixture.OpenAsync();

        var attachCommand = await fixture.RequestAsync("session/prompt",
            new { sessionId = id, prompt = new[] { new { type = "text", text = "/attach sample.png" } } });
        Assert.Contains("ACP content blocks", attachCommand.GetProperty("error").GetProperty("message").GetString());

        var attached = (await fixture.RequestAsync("_crystal/attachment/attach", new { sessionId = id, kind = "image", data = Convert.ToBase64String(png) })).GetProperty("result");
        var number = attached.GetProperty("number").GetInt32();
        var fetched = (await fixture.RequestAsync("_crystal/attachment/get", new { sessionId = id, kind = "image", number })).GetProperty("result");
        var missing = await fixture.RequestAsync("_crystal/attachment/get", new { sessionId = id, kind = "image", number = 99 });
        var invalid = await fixture.RequestAsync("_crystal/attachment/attach", new { sessionId = id, kind = "image", data = Convert.ToBase64String("nope"u8.ToArray()) });

        Assert.Equal("image/png", attached.GetProperty("mimeType").GetString());
        Assert.Equal($"crystal-resource://draft/image/{number}", attached.GetProperty("uri").GetString());
        Assert.Equal(png, fetched.GetProperty("data").GetBytesFromBase64());
        Assert.Equal(-32002, missing.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, invalid.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task DraftImages_SyncReleasesRemovedImagesAndKeepsAnImageForRetry()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
        var vision = new VisionModel();
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: static launch => launch with { Provider = "seen", Model = "eyes" },
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """
                {"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{
                  "eyes":{"contextWindow":8192,"imageInput":true},"text":{"contextWindow":8192}}}}
                """));
        var id = await fixture.OpenAsync(Notified);
        var kept = await AttachAsync();
        var removed = await AttachAsync();
        var number = kept.GetProperty("number").GetInt32();
        var prompt = new object[]
        {
            new { type = "text", text = "What is this? [Image #99]" },
            new { type = "resource_link", uri = kept.GetProperty("uri").GetString(), name = "image" }
        };

        var sync = await fixture.RequestAsync("_crystal/draft",
            new { sessionId = id, content = new[] { new { type = "attachment", kind = "image", number } } });
        Assert.True(sync.TryGetProperty("result", out _));
        var discarded = await FetchAsync(removed.GetProperty("number").GetInt32());
        Assert.Equal(-32002, discarded.GetProperty("error").GetProperty("code").GetInt32());

        var mode = await fixture.RequestAsync("session/set_mode", new { sessionId = id, modeId = "plan" });
        Assert.True(mode.TryGetProperty("result", out _));
        await SwitchModelAsync("seen/text");
        var refused = await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt });
        Assert.Contains("do not support image input", refused.GetProperty("error").GetProperty("message").GetString());
        var fetched = await FetchAsync(number);
        Assert.Equal(Convert.FromBase64String(png), fetched.GetProperty("result").GetProperty("data").GetBytesFromBase64());

        await SwitchModelAsync("seen/eyes");
        var sent = await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt });
        Assert.Equal("end_turn", sent.GetProperty("result").GetProperty("stopReason").GetString());
        Assert.Single(Assert.Single(vision.Requests).Items.OfType<MultimodalMessage>()
            .SelectMany(static message => message.Contents).OfType<ImageContent>());

        async Task<JsonElement> AttachAsync() =>
            (await fixture.RequestAsync("_crystal/attachment/attach", new { sessionId = id, kind = "image", data = png })).GetProperty("result");

        Task<JsonElement> FetchAsync(int imageNumber) =>
            fixture.RequestAsync("_crystal/attachment/get", new { sessionId = id, kind = "image", number = imageNumber });

        async Task SwitchModelAsync(string value)
        {
            var response = await fixture.RequestAsync("session/set_config_option", new { sessionId = id, configId = "model", value });
            var option = Assert.Single(response.GetProperty("result").GetProperty("configOptions").EnumerateArray(),
                static option => option.GetProperty("id").GetString() == "model");
            Assert.Equal(value, option.GetProperty("currentValue").GetString());
        }
    }

    [Fact]
    public async Task QuickPrompts_ListAndSend()
    {
        var model = new ScriptedModel(false, ScriptedModel.TextRound("quick done"));
        await using var fixture = await BridgeFixture.StartAsync(model, prepare: static (home, _) =>
        {
            var directory = Path.Combine(home.Root, "shortcuts");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "review.md"), "Review the diff.");
        });
        var id = await fixture.OpenAsync();

        var listed = (await fixture.RequestAsync("_crystal/quickPrompts/list", new { sessionId = id })).GetProperty("result");
        var sent = await fixture.RequestAsync("_crystal/quickPrompts/send", new { sessionId = id, name = "review" });
        var missing = await fixture.RequestAsync("_crystal/quickPrompts/send", new { sessionId = id, name = "nope" });

        Assert.Equal("review", listed.GetProperty("prompts")[0].GetProperty("name").GetString());
        Assert.True(sent.TryGetProperty("result", out _));
        Assert.Equal(-32002, missing.GetProperty("error").GetProperty("code").GetInt32());
        var chunk = await fixture.WaitForUpdateAsync("agent_message_chunk", static update =>
            update.GetProperty("content").GetProperty("text").GetString() == "quick done");
        var metadata = chunk.GetProperty("params").GetProperty("update").GetProperty("_meta").GetProperty("crystal");
        Assert.Equal(3, metadata.GetProperty("estimatedTokens").GetInt32());
    }

    [Fact]
    public async Task BashPreview_NotifiesOptedInClientWhenCallFinishes()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "bash", """{"command":"printf bridged"}"""),
            ScriptedModel.TextRound("done"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        fixture.OnRequest = static (method, _) => method == "session/request_permission" ? BridgeProtocolTests.Selected("once") : null;
        var id = await fixture.OpenAsync(Notified);
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "run it" } } });

        var change = await fixture.WaitForAsync(static message => Method(message) == "_crystal/bash/preview"
            && message.GetProperty("params").GetProperty("finished").GetBoolean());
        Assert.Equal("call-1", change.GetProperty("params").GetProperty("id").GetString());
        Assert.Equal(id, change.GetProperty("params").GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Catalogs_AnswerWithStructuredValues()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);

        var models = (await fixture.RequestAsync("_crystal/models", new { sessionId = id })).GetProperty("result");
        var agents = (await fixture.RequestAsync("_crystal/agents", new { sessionId = id })).GetProperty("result");
        var skills = (await fixture.RequestAsync("_crystal/skills", new { sessionId = id })).GetProperty("result");
        var mcp = (await fixture.RequestAsync("_crystal/mcp", new { sessionId = id })).GetProperty("result");
        var plugins = (await fixture.RequestAsync("_crystal/plugins", new { sessionId = id })).GetProperty("result");
        var tasks = (await fixture.RequestAsync("_crystal/tasks", new { sessionId = id })).GetProperty("result");

        var current = Assert.Single(models.GetProperty("models").EnumerateArray(), static model => model.GetProperty("current").GetBoolean());
        Assert.Equal("ollama", current.GetProperty("provider").GetString());
        Assert.False(current.TryGetProperty("baseUri", out _));
        Assert.Equal("default", current.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Object, models.GetProperty("pending").ValueKind);
        Assert.Contains(agents.GetProperty("agents").EnumerateArray(), static agent => agent.GetProperty("name").GetString() == "general");
        Assert.False(skills.GetProperty("enabled").GetBoolean());
        Assert.False(mcp.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Array, plugins.GetProperty("plugins").ValueKind);
        var previews = (await fixture.RequestAsync("_crystal/bash/previews", new { sessionId = id })).GetProperty("result");
        Assert.Empty(previews.GetProperty("previews").EnumerateArray());
        Assert.Empty(tasks.GetProperty("tasks").EnumerateArray());
    }

    [Fact]
    public async Task TaskLogs_ReportAnUnknownTaskAndBadParameters()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);

        var missing = await fixture.RequestAsync("_crystal/tasks/logs", new { sessionId = id, taskId = "task_missing" });
        var badOffset = await fixture.RequestAsync("_crystal/tasks/logs", new { sessionId = id, taskId = "task_missing", offset = "x" });
        var noId = await fixture.RequestAsync("_crystal/tasks/logs", new { sessionId = id });

        Assert.Equal(-32002, missing.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, badOffset.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, noId.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Catalogs_NeverCarryAProviderKey()
    {
        const string secret = "sk-bridge-catalog-secret-1234";
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false),
            prepare: (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                $$"""
                {
                  "leaky": {
                    "protocol": "ollama",
                    "baseUri": "http://127.0.0.1:9/",
                    "apiKey": "{{secret}}",
                    "models": { "m": { "contextWindow": 8192 } }
                  }
                }
                """));
        var id = await fixture.OpenAsync(Notified);

        foreach (var method in new[] { "_crystal/models", "_crystal/agents", "_crystal/skills", "_crystal/mcp", "_crystal/plugins", "_crystal/tasks", "_crystal/pursue/configuration" })
        {
            var reply = await fixture.RequestAsync(method, new { sessionId = id });
            Assert.True(reply.TryGetProperty("result", out _), method);
        }

        lock (fixture.Lines)
        {
            Assert.All(fixture.Lines, line => Assert.DoesNotContain(secret, line, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ModelsReport_IdentifiesCurrentSelection()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "/model" } } });

        var report = await fixture.WaitForAsync(static message => Method(message) == "_crystal/report"
            && message.GetProperty("params").GetProperty("kind").GetString() == "models");
        var models = report.GetProperty("params").GetProperty("models");
        var current = Assert.Single(models.EnumerateArray(), item => item.GetProperty("current").GetBoolean());
        Assert.False(string.IsNullOrEmpty(current.GetProperty("provider").GetString()));
        Assert.False(string.IsNullOrEmpty(current.GetProperty("model").GetString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PromptAttachmentCommands_AlwaysSendTextAndOnlySendStructuredDataWithExtensions(bool extensions)
    {
        var model = new ScriptedModel(false);
        await using var fixture = await BridgeFixture.StartAsync(model, prepare: (home, _) =>
        {
            var directory = Directory.CreateDirectory(Path.Combine(home.PromptAttachmentsDirectory, "rules"));
            File.WriteAllText(Path.Combine(directory.FullName, "prompt.json"), """{"enabled":false}""");
            File.WriteAllText(Path.Combine(directory.FullName, "work.md"), "Example prompt text");
        });
        var id = await fixture.OpenAsync(extensions ? Notified : null);
        foreach (var (command, expected) in new[]
        {
            ("/promptattach", "Disabled"),
            ("/promptattach enable rules", "Enabled 'rules'."),
            ("/promptattach reload", "Prompts reloaded.")
        })
        {
            var response = await fixture.RequestAsync("session/prompt", new
            {
                sessionId = id,
                prompt = new[] { new { type = "text", text = command } }
            });
            Assert.Equal("end_turn", response.GetProperty("result").GetProperty("stopReason").GetString());
            var chunk = await fixture.WaitForUpdateAsync("agent_message_chunk", update =>
                update.GetProperty("content").GetProperty("text").GetString()!.Contains(expected, StringComparison.Ordinal));
            var text = chunk.GetProperty("params").GetProperty("update").GetProperty("content").GetProperty("text").GetString();
            Assert.StartsWith("Prompt Attachments\n", text, StringComparison.Ordinal);
            Assert.Contains("rules", text, StringComparison.Ordinal);
        }

        if (extensions)
        {
            var report = await fixture.WaitForAsync(message => Method(message) == "_crystal/report"
                && message.GetProperty("params").GetProperty("kind").GetString() == "document"
                && message.GetProperty("params").GetProperty("document").GetProperty("blocks").GetArrayLength() == 3);
            var document = report.GetProperty("params").GetProperty("document");
            Assert.Equal("Prompt Attachments", document.GetProperty("title").GetString());
            Assert.Equal(["1", "rules", "Active", "Home"],
                document.GetProperty("blocks")[2].GetProperty("rows")[0].EnumerateArray().Select(cell => cell.GetString()));

            await fixture.WaitForAsync(message => Method(message) == "_crystal/report"
                && message.GetProperty("params").GetProperty("kind").GetString() == "document"
                && message.GetProperty("params").GetProperty("document").GetProperty("blocks")[0].GetProperty("type").GetString() == "paragraph"
                && message.GetProperty("params").GetProperty("document").GetProperty("blocks")[0].GetProperty("lines")[0].GetString()
                    == "Prompts reloaded.");
        }
        else
        {
            lock (fixture.Lines)
            {
                Assert.DoesNotContain(fixture.Lines, line =>
                {
                    using var message = JsonDocument.Parse(line);
                    return Method(message.RootElement) == "_crystal/report";
                });
            }
        }

        Assert.Empty(model.Requests);
    }

    [Theory]
    [InlineData("/access", "session")]
    [InlineData("/access default", "default")]
    public async Task AccessReports_IncludeDirectoryRules(string command, string scope)
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = command } } });

        var report = await fixture.WaitForAsync(static message => Method(message) == "_crystal/report"
            && message.GetProperty("params").GetProperty("kind").GetString() == "access");
        var access = report.GetProperty("params").GetProperty("access");
        Assert.Equal(scope, access.GetProperty("scope").GetString());
        Assert.Empty(access.GetProperty("rules").EnumerateArray());
        Assert.Equal(scope == "session", access.TryGetProperty("workspace", out var workspace));
        if (scope == "session")
        {
            Assert.Equal("write", workspace.GetProperty("mode").GetString());
            Assert.False(string.IsNullOrEmpty(workspace.GetProperty("path").GetString()));
        }
    }

    [Fact]
    public async Task Stats_ReturnsGroupedActivityAndRejectsInvalidParameters()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false, ScriptedModel.TextRound("private reply")));
        var id = await fixture.OpenAsync(Notified);
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "hi" } } });
        var page = (await fixture.RequestAsync("_crystal/stats", new
        {
            sessionId = id, scope = "session", days = 7, topTools = 2, kind = "round", limit = 1
        })).GetProperty("result");
        Assert.Equal("session", page.GetProperty("scope").GetString());
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal(1, page.GetProperty("report").GetProperty("userTurns").GetInt32());
        var row = Assert.Single(page.GetProperty("activities").EnumerateArray());
        Assert.Equal("round", row.GetProperty("kind").GetString());
        Assert.Equal("Main", row.GetProperty("scope").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("httpAttempts").ValueKind);
        Assert.Equal(1, row.GetProperty("firstTokenReports").GetInt32());
        Assert.DoesNotContain("private reply", page.GetRawText());
        var end = (await fixture.RequestAsync("_crystal/stats", new { sessionId = id, scope = "all", kind = "round", offset = 1 })).GetProperty("result");
        Assert.Empty(end.GetProperty("activities").EnumerateArray());
        Assert.True(end.GetProperty("report").GetProperty("allWorkspaces").GetBoolean());
        var bad = await fixture.RequestAsync("_crystal/stats", new { sessionId = id, days = -1 });
        Assert.Equal(-32602, bad.GetProperty("error").GetProperty("code").GetInt32());
        var wrongType = await fixture.RequestAsync("_crystal/stats", new { sessionId = id, kind = 1 });
        Assert.Equal(-32602, wrongType.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Reports_AnswerWithStructuredValues()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false));
        var id = await fixture.OpenAsync(Notified);

        var status = (await fixture.RequestAsync("_crystal/status", new { sessionId = id, full = true })).GetProperty("result");
        var tools = (await fixture.RequestAsync("_crystal/tools", new { sessionId = id })).GetProperty("result");
        var stats = (await fixture.RequestAsync("_crystal/stats", new { sessionId = id })).GetProperty("result");
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "/todos" } } });

        Assert.True(status.GetProperty("full").GetBoolean());
        Assert.Equal("ollama", status.GetProperty("status").GetProperty("provider").GetString());
        Assert.Contains(tools.GetProperty("report").GetProperty("work").EnumerateArray(), static tool => tool.GetProperty("name").GetString() == "read");
        Assert.True(stats.GetProperty("report").TryGetProperty("sessions", out _));
        var report = await fixture.WaitForAsync(static message => Method(message) == "_crystal/report"
            && message.GetProperty("params").GetProperty("kind").GetString() == "todos");
        Assert.Equal(0, report.GetProperty("params").GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ExportAndSide_Work()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false, ScriptedModel.TextRound("exported text")));
        var id = await fixture.OpenAsync(Notified);
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "hi" } } });

        var markdown = (await fixture.RequestAsync("_crystal/export", new { sessionId = id, format = "markdown" })).GetProperty("result");
        var bad = await fixture.RequestAsync("_crystal/export", new { sessionId = id, format = "yaml" });
        var emptySide = await fixture.RequestAsync("_crystal/side/ask", new { sessionId = id, question = " " });
        var cancelled = (await fixture.RequestAsync("_crystal/side/cancel", new { sessionId = id })).GetProperty("result");
        var asked = await fixture.RequestAsync("_crystal/side/ask", new { sessionId = id, question = "what was that?" });
        var side = await fixture.WaitForAsync(static message => Method(message) == "_crystal/side");
        var cleared = await fixture.RequestAsync("_crystal/side/clear", new { sessionId = id });

        Assert.Contains("exported text", markdown.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.EndsWith(".md", markdown.GetProperty("fileName").GetString(), StringComparison.Ordinal);
        Assert.Equal(-32602, bad.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, emptySide.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(cancelled.GetProperty("cancelled").GetBoolean());
        Assert.True(cleared.TryGetProperty("result", out _));
        Assert.True(asked.TryGetProperty("result", out _));
        Assert.True(side.GetProperty("params").GetProperty("side").TryGetProperty("exchanges", out _));
    }

    [Fact]
    public async Task QueueRelease_AndQueueNotification()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync(Notified);
        var held = model.Held.Task;
        var (_, first) = await fixture.StartRequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "long" } } });
        await held.WaitAsync(BridgeFixture.Wait);
        var (_, second) = await fixture.StartRequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "later" } } });
        var queue = await fixture.WaitForAsync(static message => Method(message) == "_crystal/queue"
            && message.GetProperty("params").GetProperty("items").GetArrayLength() == 1);

        var (_, third) = await fixture.StartRequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "last" } } });
        await fixture.WaitForAsync(static message => Method(message) == "_crystal/queue"
            && message.GetProperty("params").GetProperty("items").GetArrayLength() == 2);

        var next = model.Held.Task;
        await fixture.RequestAsync("_crystal/queue/release", new { sessionId = id });
        Assert.Equal("cancelled", (await first.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        await next.WaitAsync(BridgeFixture.Wait);
        var last = model.Held.Task;
        await fixture.RequestAsync("_crystal/queue/release", new { sessionId = id });
        await second.WaitAsync(BridgeFixture.Wait);
        await last.WaitAsync(BridgeFixture.Wait);
        Assert.False(third.IsCompleted);
        await fixture.NotifyAsync("session/cancel", new { sessionId = id });
        await third.WaitAsync(BridgeFixture.Wait);

        Assert.Equal("later", queue.GetProperty("params").GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task QueueRetract_ReturnsTheNewestFollowUp()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync(Notified);
        var held = model.Held.Task;
        var (_, turn) = await fixture.StartRequestAsync(
            "session/prompt",
            new { sessionId = id, prompt = new[] { new { type = "text", text = "long" } } });
        await held.WaitAsync(BridgeFixture.Wait);

        var idle = (await fixture.RequestAsync("_crystal/queue/retract", new { sessionId = id })).GetProperty("result");
        Assert.False(idle.GetProperty("retracted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, idle.GetProperty("text").ValueKind);

        var (_, older) = await fixture.StartRequestAsync(
            "session/prompt",
            new { sessionId = id, prompt = new[] { new { type = "text", text = "first" } } });
        await fixture.WaitForAsync(message => Method(message) == "_crystal/queue"
            && message.GetProperty("params").GetProperty("items").GetArrayLength() == 1);
        var (newestId, newest) = await fixture.StartRequestAsync(
            "session/prompt",
            new { sessionId = id, prompt = new[] { new { type = "text", text = "second" } } });
        var queue = await fixture.WaitForAsync(message => Method(message) == "_crystal/queue"
            && message.GetProperty("params").GetProperty("items").GetArrayLength() == 2);

        var retracted = (await fixture.RequestAsync("_crystal/queue/retract", new { sessionId = id })).GetProperty("result");
        var snapshot = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId = id })).GetProperty("result");

        Assert.Equal("second", queue.GetProperty("params").GetProperty("items")[1].GetProperty("text").GetString());
        Assert.True(retracted.GetProperty("retracted").GetBoolean());
        Assert.Equal("second", retracted.GetProperty("text").GetString());
        Assert.Equal("first", Assert.Single(snapshot.GetProperty("queue").EnumerateArray()).GetProperty("text").GetString());
        await fixture.NotifyAsync("$/cancel_request", new { requestId = newestId });
        Assert.Equal("cancelled", (await newest.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        Assert.False(older.IsCompleted);
        Assert.False(turn.IsCompleted);

        var again = (await fixture.RequestAsync("_crystal/queue/retract", new { sessionId = id })).GetProperty("result");
        var empty = (await fixture.RequestAsync("_crystal/snapshot", new { sessionId = id })).GetProperty("result");
        var done = (await fixture.RequestAsync("_crystal/queue/retract", new { sessionId = id })).GetProperty("result");

        Assert.True(again.GetProperty("retracted").GetBoolean());
        Assert.Equal("first", again.GetProperty("text").GetString());
        Assert.Empty(empty.GetProperty("queue").EnumerateArray());
        Assert.False(done.GetProperty("retracted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("text").ValueKind);
        Assert.Equal("cancelled", (await older.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());

        await fixture.NotifyAsync("session/cancel", new { sessionId = id });
        await turn.WaitAsync(BridgeFixture.Wait);
    }

    [Fact]
    public async Task QueueRetract_ResubmittingTheDraftLinkRestoresItsDocumentOnce()
    {
        var data = Convert.ToBase64String("%PDF-1.7"u8);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vision = new VisionModel
        {
            BeforeFirstResponse = token =>
            {
                held.SetResult();
                return release.Task.WaitAsync(token);
            }
        };
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: static launch => launch with { Provider = "seen", Model = "eyes" },
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """{"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"eyes":{"contextWindow":8192,"fileInput":true}}}}"""));
        var id = await fixture.OpenAsync(Notified);
        var (_, running) = await fixture.StartRequestAsync("session/prompt", TextPrompt("first"));
        await held.Task.WaitAsync(BridgeFixture.Wait);
        var (_, queued) = await fixture.StartRequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[]
            {
                new { type = "text", text = "see [Document #1]" },
                new { type = "resource", resource = new { uri = "memory://sample.pdf", mimeType = "application/pdf", blob = data } }
            }
        });
        await fixture.WaitForAsync(static message => Method(message) == "_crystal/queue"
            && message.GetProperty("params").GetProperty("items").GetArrayLength() == 1);

        var retracted = await fixture.RequestAsync("_crystal/queue/retract", new { sessionId = id });
        var draft = retracted.GetProperty("result");
        var text = draft.GetProperty("text").GetString()!;
        Assert.Equal("see [Document #1]", text);
        var reference = draft.GetProperty("content")[1];
        Assert.Equal("document", reference.GetProperty("kind").GetString());
        var uri = reference.GetProperty("uri").GetString();
        Assert.Equal("cancelled", (await queued.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        release.SetResult();
        Assert.Equal("end_turn", (await running.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        var withAttachment = new
        {
            sessionId = id,
            prompt = new object[]
            {
                new { type = "text", text },
                new { type = "resource_link", uri, name = "sample.pdf" }
            }
        };
        var resent = await fixture.RequestAsync("session/prompt", withAttachment);
        Assert.Equal("end_turn", resent.GetProperty("result").GetProperty("stopReason").GetString());
        var repeated = await fixture.RequestAsync("session/prompt", TextPrompt(text));
        Assert.Equal("end_turn", repeated.GetProperty("result").GetProperty("stopReason").GetString());

        var expired = await fixture.RequestAsync("session/prompt", withAttachment);
        Assert.Equal(-32602, expired.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(3, vision.Requests.Count);
        Assert.Single(LastUser(vision.Requests[1]).Contents, static part => part is FileContent);
        Assert.DoesNotContain(LastUser(vision.Requests[2]).Contents, static part => part is FileContent);

        object TextPrompt(string message) => new { sessionId = id, prompt = new[] { new { type = "text", text = message } } };

        static MultimodalMessage LastUser(MultimodalChatRequest request) =>
            request.Items.OfType<MultimodalMessage>()
                .Last(static message => message.Role == MultimodalChatRole.User);
    }

    [Fact]
    public async Task Recall_ReturnsAnAttachmentToTheComposer()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vision = new VisionModel
        {
            BeforeFirstResponse = async token =>
            {
                held.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        await using var fixture = await BridgeFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: static launch => launch with { Provider = "seen", Model = "files" },
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """{"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"files":{"contextWindow":8192,"fileInput":true}}}}"""));
        var id = await fixture.OpenAsync(Notified);
        var data = Convert.ToBase64String("%PDF-1.7"u8);
        var (_, running) = await fixture.StartRequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[]
            {
                new { type = "text", text = "read " },
                new { type = "resource", resource = new { uri = "memory://sample.pdf", mimeType = "application/pdf", blob = data } }
            }
        });
        await held.Task.WaitAsync(BridgeFixture.Wait);

        var recall = await fixture.RequestAsync("_crystal/recall", new { sessionId = id });
        Assert.True(recall.GetProperty("result").GetProperty("recalled").GetBoolean());
        var notification = await fixture.WaitForAsync(static message => Method(message) == "_crystal/recalled");
        var draft = notification.GetProperty("params");
        Assert.Equal("read ", draft.GetProperty("text").GetString());
        var reference = draft.GetProperty("content")[1];
        Assert.Equal("document", reference.GetProperty("kind").GetString());
        Assert.Equal("cancelled", (await running.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());

        var resent = await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new object[] { new { type = "resource_link", name = "sample.pdf", uri = reference.GetProperty("uri").GetString() } }
        });
        Assert.Equal("end_turn", resent.GetProperty("result").GetProperty("stopReason").GetString());
        Assert.Single(vision.Requests[1].Items.OfType<MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<FileContent>());
    }

    [Fact]
    public async Task Compaction_IsAnEntityWithTheCapability()
    {
        await using var fixture = await StartWithCompactionModelAsync(
            ScriptedModel.TextRound("first"),
            ScriptedModel.TextRound("second"));
        var id = await fixture.OpenAsync(new { session = new { compaction = new { } } });
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "one" } } });
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "two" } } });

        await fixture.RequestAsync("_crystal/compact", new { sessionId = id, full = true });

        var updates = fixture.Updates().Where(static update => update.GetProperty("sessionUpdate").GetString() is "compaction_update" or "compaction_summary_chunk").ToArray();
        Assert.Equal("in_progress", updates[0].GetProperty("status").GetString());
        var compactionId = updates[0].GetProperty("compactionId").GetString();
        Assert.All(updates, update => Assert.Equal(compactionId, update.GetProperty("compactionId").GetString()));
        Assert.Equal("completed", updates[^1].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Compaction_WithoutTheCapability_SendsNoCompactionUpdate()
    {
        await using var fixture = await StartWithCompactionModelAsync(ScriptedModel.TextRound("first"));
        var id = await fixture.OpenAsync();
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "one" } } });

        await fixture.RequestAsync("_crystal/compact", new { sessionId = id, full = true });

        Assert.DoesNotContain(fixture.Updates(), static update => update.GetProperty("sessionUpdate").GetString() is "compaction_update" or "compaction_summary_chunk");
    }

    private static Task<BridgeFixture> StartWithCompactionModelAsync(params IReadOnlyList<ChatStreamEvent>[] rounds) =>
        BridgeFixture.StartAsync(
            new ScriptedModel(false, rounds)
            {
                Summary = """
                    ## Objective
                    - Continue earlier work.
                    ## User Requirements & Constraints
                    - (none)
                    ## Technical Context
                    - (none)
                    ## Decisions & Rationale
                    - (none)
                    ## Work State
                    ### Completed
                    - Reviewed earlier work.
                    ### Active
                    - (none)
                    ### Blocked
                    - (none)
                    ## Implementation Details
                    - (none)
                    ## Verification & Evidence
                    - (none)
                    ## Known Issues & Risks
                    - (none)
                    ## Next Move
                    1. Continue earlier work.
                    2. (none)
                    3. (none)
                    ## Relevant Files
                    - (none)
                    """
            },
            options: static launch => launch with { Provider = "scripted", Model = "summary" },
            prepare: static (home, _) => File.WriteAllText(home.ProvidersPath,
                """{"scripted":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"summary":{"contextWindow":16000}}}}"""));

    [Fact]
    public async Task Fork_BranchesASavedSessionAndLeavesTheSourceAlone()
    {
        await using var fixture = await BridgeFixture.StartAsync(new ScriptedModel(false, ScriptedModel.TextRound("origin"), ScriptedModel.TextRound("branch")));
        var id = await fixture.OpenAsync();
        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "base" } } });
        var store = new SessionStore(new CrystalHome(fixture.Home));
        Assert.True(store.TryLoad(id, out var before));

        var forked = await fixture.RequestAsync("session/fork", new { sessionId = id, cwd = fixture.Workspace, mcpServers = Array.Empty<object>() });
        var fork = forked.GetProperty("result").GetProperty("sessionId").GetString()!;
        await fixture.RequestAsync("session/prompt", new { sessionId = fork, prompt = new[] { new { type = "text", text = "more" } } });
        var byExtension = await fixture.RequestAsync("_crystal/session/fork", new { sessionId = id, cwd = fixture.Workspace });

        Assert.NotEqual(id, fork);
        Assert.True(forked.GetProperty("result").TryGetProperty("configOptions", out _));
        Assert.True(store.TryLoad(id, out var after));
        Assert.Equal(before.UserTurns, after.UserTurns);
        Assert.Equal(before.Items.Count, after.Items.Count);
        Assert.True(store.TryLoad(fork, out var branch));
        Assert.Equal(2, branch.UserTurns);
        Assert.NotEqual(fork, byExtension.GetProperty("result").GetProperty("sessionId").GetString());
        await fixture.WaitForUpdateAsync("user_message_chunk", static update =>
            update.GetProperty("content").GetProperty("text").GetString() == "base");
    }

    [Fact]
    public async Task Children_WithoutTheOptIn_UpdateTheParentTaskCall()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("task-1", "task", """{"agent":"general","label":"look around","prompt":"Say hi"}"""),
            ScriptedModel.TextRound("child says hi"),
            ScriptedModel.TextRound("parent done"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Agents = "on", Approval = "full" });
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "delegate" } } });

        lock (fixture.Lines)
        {
            Assert.DoesNotContain(fixture.Lines, static line => line.Contains("subagent_update", StringComparison.Ordinal));
        }

        var task = fixture.Updates().Where(static update => update.TryGetProperty("toolCallId", out var call) && call.GetString() == "task-1").ToArray();
        Assert.Contains(task, static update => update.TryGetProperty("_meta", out var meta)
            && meta.GetProperty("crystal").TryGetProperty("child", out var child)
            && child.GetProperty("label").GetString() == "look around");
        Assert.Contains(task, static update => update.TryGetProperty("content", out var content)
            && content[0].GetProperty("content").GetProperty("text").GetString() == "child says hi");
        var children = (await fixture.RequestAsync("_crystal/children/list", new { sessionId = id })).GetProperty("result").GetProperty("children");
        var childId = children[0].GetProperty("id").GetString();
        Assert.All(fixture.Lines.Where(static line => line.Contains("\"session/update\"", StringComparison.Ordinal)), line =>
            Assert.DoesNotContain("\"sessionId\":\"" + childId + "\"", line, StringComparison.Ordinal));
        var full = (await fixture.RequestAsync("_crystal/children/get", new { sessionId = id, childSessionId = childId })).GetProperty("result");
        Assert.True(full.GetProperty("child").TryGetProperty("archive", out _));
    }

    [Fact]
    public async Task Children_WithTheOptIn_AreAnnouncedSessions()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("task-1", "task", """{"agent":"general","label":"look around","prompt":"Say hi"}"""),
            ScriptedModel.TextRound("child says hi"),
            ScriptedModel.TextRound("parent done"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Agents = "on", Approval = "full" });
        var id = await fixture.OpenAsync(Subagents);

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "delegate" } } });

        var lines = fixture.Lines.Select(static line => JsonDocument.Parse(line).RootElement).ToArray();
        var announce = Array.FindIndex(lines, static message => Method(message) == "session/update"
            && message.GetProperty("params").GetProperty("update").GetProperty("sessionUpdate").GetString() == "subagent_update");
        Assert.True(announce >= 0);
        var announcement = lines[announce].GetProperty("params");
        Assert.Equal(id, announcement.GetProperty("sessionId").GetString());
        var childId = announcement.GetProperty("update").GetProperty("sessionId").GetString();
        Assert.Equal("look around", announcement.GetProperty("update").GetProperty("title").GetString());
        var firstChild = Array.FindIndex(lines, message => Method(message) == "session/update"
            && message.GetProperty("params").GetProperty("sessionId").GetString() == childId);
        Assert.True(firstChild > announce);
        Assert.Contains(lines, message => Method(message) == "session/update"
            && message.GetProperty("params").GetProperty("sessionId").GetString() == childId
            && message.GetProperty("params").GetProperty("update").GetProperty("sessionUpdate").GetString() == "agent_message_chunk");
        Assert.Contains(lines, static message => Method(message) == "session/update"
            && message.GetProperty("params").GetProperty("update").GetProperty("sessionUpdate").GetString() == "subagent_update"
            && message.GetProperty("params").GetProperty("update").GetProperty("state").GetProperty("state").GetString() == "idle");
    }

    [Fact]
    public async Task ChildApproval_WithoutTheOptIn_UsesTheParentSessionAndTaskCall()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("task-1", "task", """{"agent":"general","label":"runner","prompt":"Run it"}"""),
            ScriptedModel.ToolRound("child-call", "bash", """{"command":"echo child"}"""),
            ScriptedModel.TextRound("child done"),
            ScriptedModel.TextRound("parent done"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Agents = "on" });
        fixture.OnRequest = static (method, _) => method == "session/request_permission" ? BridgeProtocolTests.Selected("once") : null;
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "delegate" } } });

        var request = (await fixture.WaitForAsync(static message => Method(message) == "session/request_permission"
            && message.GetProperty("params").GetProperty("_meta").GetProperty("crystal").TryGetProperty("child", out _))).GetProperty("params");
        Assert.Equal(id, request.GetProperty("sessionId").GetString());
        Assert.Equal("task-1", request.GetProperty("toolCall").GetProperty("toolCallId").GetString());
        Assert.StartsWith("Child runner: ", request.GetProperty("toolCall").GetProperty("title").GetString(), StringComparison.Ordinal);
        var child = request.GetProperty("_meta").GetProperty("crystal").GetProperty("child");
        Assert.Equal("child-call", child.GetProperty("toolCallId").GetString());
        Assert.DoesNotContain(fixture.Updates(), static update => update.TryGetProperty("toolCallId", out var call) && call.GetString() == "child-call");
    }

    [Fact]
    public async Task ChildApproval_WithTheOptIn_UsesTheChildSession()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("task-1", "task", """{"agent":"general","label":"runner","prompt":"Run it"}"""),
            ScriptedModel.ToolRound("child-call", "bash", """{"command":"echo child"}"""),
            ScriptedModel.TextRound("child done"),
            ScriptedModel.TextRound("parent done"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Agents = "on" });
        fixture.OnRequest = static (method, _) => method == "session/request_permission" ? BridgeProtocolTests.Selected("once") : null;
        var id = await fixture.OpenAsync(Subagents);

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "delegate" } } });

        var request = (await fixture.WaitForAsync(static message => Method(message) == "session/request_permission"
            && message.GetProperty("params").GetProperty("toolCall").GetProperty("toolCallId").GetString() == "child-call")).GetProperty("params");
        Assert.NotEqual(id, request.GetProperty("sessionId").GetString());
        var childId = request.GetProperty("sessionId").GetString();
        Assert.Contains(fixture.Lines.Select(static line => JsonDocument.Parse(line).RootElement), message =>
            Method(message) == "session/update"
            && message.GetProperty("params").GetProperty("sessionId").GetString() == childId
            && message.GetProperty("params").GetProperty("update").TryGetProperty("toolCallId", out var call)
            && call.GetString() == "child-call");
    }

    [Fact]
    public async Task PrivateSubagentsCapability_UsesTheParentTaskCall()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("task-1", "task", """{"agent":"general","label":"x","prompt":"Say hi"}"""),
            ScriptedModel.TextRound("hi"),
            ScriptedModel.TextRound("done"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Agents = "on", Approval = "full" });
        var id = await fixture.OpenAsync(new { _meta = new { crystal = new { subagents = new { } } } });

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "delegate" } } });

        lock (fixture.Lines)
        {
            Assert.DoesNotContain(fixture.Lines, static line => line.Contains("subagent_update", StringComparison.Ordinal));
        }

        Assert.Contains(fixture.Updates(), static update =>
            update.TryGetProperty("toolCallId", out var call) && call.GetString() == "task-1"
            && update.TryGetProperty("content", out var content) && content.GetArrayLength() > 0
            && content[0].GetProperty("content").GetProperty("text").GetString() == "hi");
    }

    private static string? Method(JsonElement message) =>
        message.TryGetProperty("method", out var method) ? method.GetString() : null;
}
