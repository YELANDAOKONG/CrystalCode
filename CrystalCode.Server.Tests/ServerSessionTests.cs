using System.Net;
using System.Text;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Tests.Support;

using Xunit;

namespace CrystalCode.Server.Tests;

public sealed class ServerSessionTests
{
    [Fact]
    public async Task DefaultEstimator_PreservesSelectionAndResolvesToClassicWithoutFallback()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false),
            options: options => options with { TokenEstimator = "default" });
        await fixture.WaitReadyAsync();
        var http = fixture.Http;
        var status = await PutAsync(fixture, http, "/estimator", new { type = "builtin", name = "default" });
        Assert.Equal("default", status.GetProperty("active").GetProperty("name").GetString());
        Assert.Equal("default", status.GetProperty("configured").GetProperty("name").GetString());
        Assert.Equal("classic", status.GetProperty("resolved").GetProperty("name").GetString());
        var preview = await fixture.PostAsync(http, "/estimator/estimate", new { text = "abcdefghij" });
        Assert.Equal(3, preview.GetProperty("tokens").GetInt32());
        Assert.False(preview.GetProperty("fallback").GetBoolean());
    }

    [Fact]
    public async Task Estimator_SeparatesLaunchChoiceSavedChoiceAndReadOnlyPreview()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false),
            options: options => options with { TokenEstimator = "adaptive" });
        await fixture.WaitReadyAsync();
        var http = fixture.Http;
        var catalog = await fixture.GetAsync(http, "/estimators");
        Assert.Contains(catalog.GetProperty("estimators").EnumerateArray(), item => item.GetProperty("type").GetString() == "provider");
        var saved = await PutAsync(fixture, http, "/estimator", new { type = "builtin", name = "heuristic" });
        Assert.Equal("adaptive", saved.GetProperty("active").GetProperty("name").GetString());
        Assert.Equal("heuristic", saved.GetProperty("configured").GetProperty("name").GetString());
        Assert.True(saved.GetProperty("restartRequired").GetBoolean());
        var preview = await fixture.PostAsync(http, "/estimator/estimate",
            new { text = "abcdefghij", provider = "ollama", model = "qwen3:8b", estimator = new { type = "builtin", name = "classic" } });
        Assert.Equal(3, preview.GetProperty("tokens").GetInt32());
        Assert.False(preview.GetProperty("fallback").GetBoolean());
        var stats = await fixture.GetAsync(http, "/estimator/statistics");
        Assert.True(stats.GetProperty("supported").GetBoolean());
        Assert.Equal(0, stats.GetProperty("samples").GetInt64());
        Assert.False(Directory.Exists(Path.Combine(fixture.Home, "estimators")));
        var reset = await http.DeleteAsync("/estimator/statistics");
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var options = await PutAsync(fixture, http, "/options/token_estimator", new { value = "provider" });
        Assert.Equal("provider", Option(options, "token_estimator").GetProperty("current").GetString());
        var status = await fixture.GetAsync(http, "/estimator");
        Assert.Equal("adaptive", status.GetProperty("resolved").GetProperty("name").GetString());
        Assert.Equal("provider", status.GetProperty("configured").GetProperty("type").GetString());
        var invalid = await http.PostAsync("/estimator/estimate", ServerFixture.Body(new { text = "test", model = "unknown" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Estimator_ScopesAndBusyRefusal()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        var issued = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "operate" });
        using var work = fixture.Client("work", issued.GetProperty("token").GetString());
        var denied = await work.PutAsync("/options/token_estimator", ServerFixture.Body(new { value = "auto" }));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await work.DeleteAsync("/estimator/statistics")).StatusCode);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var estimate = await fixture.PostAsync(work, "/estimator/estimate", new { text = "你好", estimator = new { type = "provider" } });
        Assert.Equal(2, estimate.GetProperty("tokens").GetInt32());
        Assert.True(estimate.GetProperty("fallback").GetBoolean());
        var refused = await fixture.Http.PutAsync("/estimator", ServerFixture.Body(new { type = "auto" }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
    }

    [Fact]
    public async Task Snapshot_ProgressKeepsAdvancingUntilTurnEnds()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        var chunk = await events.WaitForAsync("stream.text");
        Assert.Equal(2, chunk.GetProperty("data").GetProperty("estimatedTokens").GetInt32());
        var first = (await fixture.GetAsync(fixture.Http, "/snapshot")).GetProperty("progress");
        Assert.Equal("writing", first.GetProperty("phase").GetString());
        await Task.Delay(TimeSpan.FromMilliseconds(20));
        var next = (await fixture.GetAsync(fixture.Http, "/snapshot")).GetProperty("progress");
        Assert.True(next.GetProperty("elapsedMilliseconds").GetInt64() > first.GetProperty("elapsedMilliseconds").GetInt64());

        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        await events.WaitForAsync("turn.finished");
        var finished = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.False(finished.TryGetProperty("progress", out _));
    }

    [Fact]
    public async Task Stats_ReadsFilteredActivityWithoutPublishingAReport()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("private reply")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "private input" });
        await events.WaitForAsync("turn.finished");

        var page = await fixture.GetAsync(fixture.Http, "/stats?scope=session&days=7&topTools=2&kind=round&limit=1");
        Assert.Equal("session", page.GetProperty("scope").GetString());
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal(1, page.GetProperty("report").GetProperty("userTurns").GetInt32());
        var row = Assert.Single(page.GetProperty("activities").EnumerateArray());
        Assert.Equal("round", row.GetProperty("kind").GetString());
        Assert.Equal("Main", row.GetProperty("scope").GetString());
        Assert.Equal(1, row.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("httpAttempts").ValueKind);
        Assert.Equal(1, row.GetProperty("firstTokenReports").GetInt32());
        Assert.DoesNotContain("private reply", page.GetRawText());
        var end = await fixture.GetAsync(fixture.Http, "/stats?scope=all&kind=round&offset=1");
        Assert.True(end.GetProperty("report").GetProperty("allWorkspaces").GetBoolean());
        Assert.Empty(end.GetProperty("activities").EnumerateArray());
        Assert.DoesNotContain("report.stats", events.Types());
        foreach (var invalid in new[] { "scope=other", "days=0", "days=bad", "topTools=101", "offset=-1", "limit=501", "kind=other" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Http.GetAsync("/stats?" + invalid)).StatusCode);
        }
    }

    [Fact]
    public async Task Turn_StreamsEventsAndSnapshotHoldsTheConversation()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("Hello there.")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        var accepted = await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        var finished = await events.WaitForAsync("turn.finished");
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");

        var elapsed = finished.GetProperty("data").GetProperty("elapsedMilliseconds").GetInt64();
        Assert.Equal(elapsed, snapshot.GetProperty("lastTurn").GetProperty("elapsedMilliseconds").GetInt64());
        Assert.True(accepted.GetProperty("turnActive").GetBoolean());
        var types = events.Types();
        Assert.Contains("message.sent", types);
        Assert.Contains("stream.text", types);
        Assert.True(types.ToList().IndexOf("turn.started") < types.ToList().IndexOf("turn.finished"));
        var conversation = snapshot.GetProperty("conversation").EnumerateArray().ToArray();
        Assert.Equal("hi", conversation[0].GetProperty("text").GetString());
        Assert.Equal("Hello there.", conversation[^1].GetProperty("text").GetString());
        Assert.True(snapshot.GetProperty("lastSeq").GetInt64() > 0);
        Assert.Equal("ready", snapshot.GetProperty("state").GetString());
        var response = await fixture.GetAsync(fixture.Http, "/session/stats");
        Assert.True(response.GetProperty("lastSeq").GetInt64() >= snapshot.GetProperty("lastSeq").GetInt64());
        var stats = response.GetProperty("sessionStats");
        Assert.Equal(snapshot.GetProperty("sessionStats").GetRawText(), stats.GetRawText());
        Assert.Equal(1, stats.GetProperty("turns").GetInt32());
        Assert.Equal(snapshot.GetProperty("chrome").GetProperty("userTurns").GetInt32(), stats.GetProperty("turns").GetInt32());
        Assert.Contains("session.stats.changed", types);
        Assert.NotEmpty(snapshot.GetProperty("commands").EnumerateArray());
    }

    [Fact]
    public async Task TurnFailure_IsSharedAndRestoredBySnapshotAndResume()
    {
        const string providerDetail = "private provider diagnostic";
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false,
            [new ChatCandidateCompleted(0, new FinishReason(providerDetail))]));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        var error = await events.WaitForAsync("error");
        await events.WaitForAsync("turn.finished");
        Assert.False(error.TryGetProperty("target", out _));
        var data = error.GetProperty("data");
        Assert.True(data.GetProperty("turnFailure").GetBoolean());
        Assert.DoesNotContain(providerDetail, data.GetRawText(), StringComparison.Ordinal);

        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        var failure = Assert.Single(snapshot.GetProperty("conversation").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "turn_failure");
        Assert.Equal(data.GetProperty("text").GetString(), failure.GetProperty("text").GetString());

        var id = snapshot.GetProperty("sessionId").GetString();
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/clear" });
        await fixture.PostAsync(fixture.Http, "/input", new { text = $"/resume {id}" });
        var replay = await events.WaitForAsync("conversation.replayed");
        var restored = Assert.Single(replay.GetProperty("data").GetProperty("items").EnumerateArray(),
            item => item.GetProperty("kind").GetString() == "turn_failure");
        Assert.Equal(failure.GetProperty("text").GetString(), restored.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Events_ResumeAfterASequenceWithoutRepeats()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("one"), TextRound("two")));
        await fixture.WaitReadyAsync();
        using (var first = await fixture.OpenEventsAsync(fixture.Http))
        {
            await fixture.PostAsync(fixture.Http, "/input", new { text = "a" });
            await first.WaitForAsync("turn.finished");
        }

        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        var cursor = snapshot.GetProperty("lastSeq").GetInt64();
        using var second = await fixture.OpenEventsAsync(fixture.Http, cursor);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "b" });
        await second.WaitForAsync("turn.finished");

        lock (second.Seen)
        {
            Assert.All(second.Seen, value => Assert.True(value.GetProperty("seq").GetInt64() > cursor));
            Assert.DoesNotContain(second.Seen, value => value.GetProperty("type").GetString() == "session.started");
        }
    }

    [Fact]
    public async Task Chrome_NamesTheProvider()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/mode", new { action = "cycle" });
        var changed = await events.WaitForAsync("chrome.changed");

        var chrome = changed.GetProperty("data").GetProperty("chrome");
        Assert.Equal("ollama", chrome.GetProperty("provider").GetString());
        Assert.False(string.IsNullOrEmpty(chrome.GetProperty("sessionId").GetString()));
    }

    [Fact]
    public async Task Mcp_KeepsADisabledServerListedSoItCanBeEnabledAgain()
    {
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false),
            prepare: static (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "mcp.json"),
                """{"mcpServers":{"tools":{"command":"crystal-no-such-command-for-tests","enabled":false}}}"""));
        await fixture.WaitReadyAsync();

        var listed = await fixture.GetAsync(fixture.Http, "/mcp");
        var server = Assert.Single(listed.GetProperty("servers").EnumerateArray());
        Assert.Equal("tools", server.GetProperty("name").GetString());
        Assert.Equal("disabled", server.GetProperty("status").GetString());
        Assert.False(server.GetProperty("enabled").GetBoolean());
        Assert.True(server.GetProperty("effective").GetBoolean());
        Assert.False(server.TryGetProperty("command", out _));
    }

    [Fact]
    public async Task SideModelTuning_IsAnOptionAndPartOfChrome()
    {
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false),
            prepare: (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """
                {
                  "side": {
                    "protocol": "ollama",
                    "baseUri": "http://127.0.0.1:9/",
                    "models": { "tuned": { "contextWindow": 8192, "serviceTiers": ["flex"], "speeds": ["fast"] } }
                  }
                }
                """));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        var model = await PutAsync(fixture, fixture.Http, "/options/approval_model", new { value = "side/tuned" });
        Assert.Equal("off", Option(model, "approval_model_enabled").GetProperty("current").GetString());
        Assert.Equal("side/tuned", Option(model, "approval_model").GetProperty("current").GetString());
        await PutAsync(fixture, fixture.Http, "/options/approval_model_enabled", new { value = true });
        var speed = await PutAsync(fixture, fixture.Http, "/options/approval_speed", new { value = "fast" });
        var changed = await events.WaitForAsync(
            "chrome.changed",
            static value => value.GetProperty("data").GetProperty("chrome").GetProperty("reviewer") is { ValueKind: JsonValueKind.Object } reviewer
                && reviewer.GetProperty("speed").GetString() == "Speed Fast");

        Assert.Equal("fast", Option(speed, "approval_speed").GetProperty("current").GetString());
        var cleared = await PutAsync(fixture, fixture.Http, "/options/approval_speed", new { value = "unset" });
        Assert.Equal("unset", Option(cleared, "approval_speed").GetProperty("current").GetString());
        await events.WaitForAsync(
            "chrome.changed",
            static value => value.GetProperty("data").GetProperty("chrome").GetProperty("reviewer") is { ValueKind: JsonValueKind.Object } reviewer
                && reviewer.GetProperty("speed").GetString() == string.Empty);
        await PutAsync(fixture, fixture.Http, "/options/approval_speed", new { value = "fast" });
        var chrome = changed.GetProperty("data").GetProperty("chrome");
        Assert.Equal(JsonValueKind.Null, chrome.GetProperty("compaction").ValueKind);
        Assert.Equal(JsonValueKind.Null, chrome.GetProperty("image").ValueKind);
        Assert.Equal(JsonValueKind.Null, chrome.GetProperty("audio").ValueKind);
        Assert.Equal(JsonValueKind.Null, chrome.GetProperty("video").ValueKind);
        Assert.Equal(JsonValueKind.Null, chrome.GetProperty("document").ValueKind);

        var disabled = await PutAsync(fixture, fixture.Http, "/options/approval_model_enabled", new { value = false });
        Assert.Equal("off", Option(disabled, "approval_model_enabled").GetProperty("current").GetString());
        Assert.Equal("side/tuned", Option(disabled, "approval_model").GetProperty("current").GetString());
        Assert.Equal("fast", Option(disabled, "approval_speed").GetProperty("current").GetString());
    }

    [Fact]
    public async Task Reports_GoOnlyToTheRequestingClient()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        using var alice = fixture.Client("alice");
        using var bob = fixture.Client("bob");
        using var aliceEvents = await fixture.OpenEventsAsync(alice);
        using var bobEvents = await fixture.OpenEventsAsync(bob);

        await fixture.PostAsync(alice, "/input", new { text = "/status" });
        await fixture.PostAsync(bob, "/input", new { text = "/help" });
        await aliceEvents.WaitForAsync("report.status");
        await fixture.PostAsync(alice, "/input", new { text = "/access" });
        await aliceEvents.WaitForAsync("report.access");
        await bobEvents.WaitForAsync("report.help");
        await fixture.PostAsync(alice, "/mode", new { action = "cycle" });
        await bobEvents.WaitForAsync("chrome.changed");

        Assert.DoesNotContain("report.help", aliceEvents.Types());
        Assert.DoesNotContain("report.status", bobEvents.Types());
        Assert.DoesNotContain("report.access", bobEvents.Types());
    }

    [Fact]
    public async Task Title_RenamesChromeSnapshotAndSavedListAndRequiresAdmin()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("done")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "First message" });
        await events.WaitForAsync("turn.finished");

        var issued = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "operate" });
        using var operate = fixture.Client("operator", issued.GetProperty("token").GetString());
        using var forbidden = await operate.PostAsync("/input", ServerFixture.Body(new { text = "/title Forbidden" }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var hiddenSeparator = await operate.PostAsync("/input", ServerFixture.Body(new { text = "/ti\u2063tle Forbidden" }));
        Assert.Equal(HttpStatusCode.Forbidden, hiddenSeparator.StatusCode);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "/title clear" });
        await events.WaitForAsync("chrome.changed", static value =>
            value.GetProperty("data").GetProperty("chrome").GetProperty("topic").GetString() == "clear");
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.Equal("clear", snapshot.GetProperty("chrome").GetProperty("topic").GetString());
        Assert.False(snapshot.GetProperty("turnActive").GetBoolean());
        var commands = snapshot.GetProperty("commands").EnumerateArray().ToArray();
        var title = Assert.Single(commands, command => command.GetProperty("name").GetString() == "title");
        Assert.False(title.TryGetProperty("arguments", out _));
        var sessions = await fixture.GetAsync(fixture.Http, "/sessions");
        Assert.Equal("clear", sessions.GetProperty("sessions")[0].GetProperty("topic").GetString());
    }

    [Theory]
    [InlineData("/clear")]
    [InlineData("/new")]
    public async Task Clear_PublishesEmptyTopicBeforeRedrawAndSnapshotFollowsIt(string command)
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("done")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "First message" });
        await events.WaitForAsync("turn.finished");
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/title Keep this" });
        await events.WaitForAsync("chrome.changed", static value =>
            value.GetProperty("data").GetProperty("chrome").GetProperty("topic").GetString() == "Keep this");

        await fixture.PostAsync(fixture.Http, "/input", new { text = command });
        var cleared = await events.WaitForAsync("conversation.cleared");
        JsonElement changed;
        lock (events.Seen)
        {
            changed = events.Seen.Last(static value =>
                value.GetProperty("type").GetString() == "chrome.changed"
                && value.GetProperty("data").GetProperty("chrome").GetProperty("topic").GetString() == "");
        }

        Assert.True(changed.GetProperty("seq").GetInt64() < cleared.GetProperty("seq").GetInt64());
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.Equal(string.Empty, snapshot.GetProperty("chrome").GetProperty("topic").GetString());
        Assert.Equal(
            changed.GetProperty("data").GetProperty("chrome").GetProperty("sessionId").GetString(),
            snapshot.GetProperty("chrome").GetProperty("sessionId").GetString());
        Assert.Equal(
            snapshot.GetProperty("sessionId").GetString(),
            snapshot.GetProperty("chrome").GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Title_WhileBusyIsRefusedWithoutStoppingTheTurn()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/title Original" });
        await fixture.PostAsync(fixture.Http, "/input", new { text = "Keep working" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);

        var refused = await fixture.PostAsync(fixture.Http, "/input", new { text = "/title Changed" });
        Assert.False(refused.GetProperty("accepted").GetBoolean());
        Assert.Equal("Finish the current turn before using /title.", refused.GetProperty("error").GetString());
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.True(snapshot.GetProperty("turnActive").GetBoolean());
        Assert.True(snapshot.GetProperty("turnElapsedMilliseconds").GetInt64() >= 0);
        Assert.Equal(0, snapshot.GetProperty("turnToolCalls").GetInt32());
        Assert.Equal("Original", snapshot.GetProperty("chrome").GetProperty("topic").GetString());
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
    }

    [Fact]
    public async Task TopicNaming_ReachesEveryClientEvenWhenOneAskedForIt()
    {
        var model = new ScriptedModel(false, TextRound("done"), TextRound("Tidy the build"), TextRound("Repair the build"));
        await using var fixture = await ServerFixture.StartAsync(model, options: static launch => launch with { Topic = "on" });
        await fixture.WaitReadyAsync();
        using var alice = fixture.Client("alice");
        using var bob = fixture.Client("bob");
        using var aliceEvents = await fixture.OpenEventsAsync(alice);
        using var bobEvents = await fixture.OpenEventsAsync(bob);

        await fixture.PostAsync(alice, "/input", new { text = "clean the build" });
        await bobEvents.WaitForAsync("activity.changed", static value =>
            value.GetProperty("data").GetProperty("activity").GetString() == "naming_topic");
        await bobEvents.WaitForAsync("chrome.changed", static value =>
            value.GetProperty("data").GetProperty("chrome").GetProperty("topic").GetString() == "Tidy the build");

        await fixture.PostAsync(alice, "/input", new { text = "/topic regenerate" });
        var note = await bobEvents.WaitForAsync("note", static value =>
            value.GetProperty("data").GetProperty("text").GetString() == "Topic  Repair the build");
        Assert.Equal("note", note.GetProperty("type").GetString());
        await aliceEvents.WaitForAsync("note", static value =>
            value.GetProperty("data").GetProperty("text").GetString() == "Topic  Repair the build");

        var sessions = await fixture.GetAsync(bob, "/sessions");
        Assert.Equal("Repair the build", sessions.GetProperty("sessions")[0].GetProperty("topic").GetString());
        var snapshot = await fixture.GetAsync(bob, "/snapshot");
        Assert.Equal("Repair the build", snapshot.GetProperty("chrome").GetProperty("topic").GetString());
    }

    [Fact]
    public async Task Snapshot_KeepsApprovalPassesAfterTheTurn()
    {
        var model = new ScriptedModel(false, ToolRound("call-1", "list", "{}"), TextRound("done"));
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "look" });
        await events.WaitForAsync("approval.passed");
        await events.WaitForAsync("turn.finished");
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");

        var passed = Assert.Single(snapshot.GetProperty("approvals").EnumerateArray());
        Assert.Equal("call-1", passed.GetProperty("call").GetProperty("callId").GetString());
        Assert.Equal("policy", passed.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Queries_ListModelsOptionsSessionsAndCatalogsAsData()
    {
        var model = new ScriptedModel(false, TextRound("saved"));
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        await events.WaitForAsync("turn.finished");

        var models = await fixture.GetAsync(fixture.Http, "/models");
        var options = await fixture.GetAsync(fixture.Http, "/options");
        var sessions = await fixture.GetAsync(fixture.Http, "/sessions");
        var agents = await fixture.GetAsync(fixture.Http, "/agents");
        var skills = await fixture.GetAsync(fixture.Http, "/skills");
        var mcp = await fixture.GetAsync(fixture.Http, "/mcp");
        var plugins = await fixture.GetAsync(fixture.Http, "/plugins");
        var tasks = await fixture.GetAsync(fixture.Http, "/tasks");
        var missing = await fixture.Http.GetAsync("/tasks/task_missing/logs");

        var current = Assert.Single(models.GetProperty("models").EnumerateArray(), static entry => entry.GetProperty("current").GetBoolean());
        Assert.False(current.TryGetProperty("baseUri", out _));
        Assert.Equal("default", current.GetProperty("type").GetString());
        Assert.Contains(options.GetProperty("options").EnumerateArray(), static option => option.GetProperty("id").GetString() == "approval");
        Assert.Contains(sessions.GetProperty("sessions").EnumerateArray(), static saved =>
            saved.GetProperty("current").GetBoolean() && saved.GetProperty("open").GetBoolean()
            && saved.GetProperty("source").GetString() == "server"
            && saved.GetProperty("category").GetString() == "interactive");
        Assert.Contains(agents.GetProperty("agents").EnumerateArray(), static agent => agent.GetProperty("name").GetString() == "general");
        Assert.False(skills.GetProperty("enabled").GetBoolean());
        Assert.False(mcp.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Array, plugins.GetProperty("plugins").ValueKind);
        var previews = await fixture.GetAsync(fixture.Http, "/bash/previews");
        Assert.Empty(previews.GetProperty("previews").EnumerateArray());
        Assert.Empty(tasks.GetProperty("tasks").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task NativeTools_UsesTheProviderSwitch()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        foreach (var enabled in new[] { false, true })
        {
            var result = await PutAsync(fixture, fixture.Http, "/options/native_tools", new { value = enabled });
            Assert.Equal(enabled ? "on" : "off", Option(result, "native_tools").GetProperty("current").GetString());
        }
    }

    [Fact]
    public async Task PutOption_AppliesNextTurnWhileBusyWithoutWritingSlashHistory()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();

        var idle = await PutAsync(fixture, fixture.Http, "/options/approval", new { value = "edit" });
        var unknown = await fixture.Http.PutAsync("/options/nope", ServerFixture.Body(new { value = "x" }));
        var unoffered = await fixture.Http.PutAsync("/options/approval", ServerFixture.Body(new { value = "sometimes" }));
        var switched = await PutAsync(fixture, fixture.Http, "/options/estimated_tokens", new { value = true });
        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var busy = await PutAsync(fixture, fixture.Http, "/options/mode", new { value = "plan" });

        Assert.False(idle.GetProperty("pending").GetBoolean());
        Assert.Equal("edit", Option(idle, "approval").GetProperty("current").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unoffered.StatusCode);
        Assert.Equal("on", Option(switched, "estimated_tokens").GetProperty("current").GetString());
        Assert.True(busy.GetProperty("pending").GetBoolean());
        Assert.Equal("work", Option(busy, "mode").GetProperty("current").GetString());
        Assert.Equal("plan", busy.GetProperty("pendingSettings").GetProperty("mode").GetString());
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        var history = await File.ReadAllTextAsync(new CrystalHome(fixture.Home).PromptHistoryPath);
        Assert.Contains("long task", history, StringComparison.Ordinal);
        Assert.DoesNotContain("/approval edit", history, StringComparison.Ordinal);
        Assert.DoesNotContain("/tokens on", history, StringComparison.Ordinal);
        Assert.DoesNotContain("/mode plan", history, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PutOption_EnforcesSettingScopeAndReportsARefusal()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        var issued = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "operate" });
        using var work = fixture.Client("work", issued.GetProperty("token").GetString());

        var approval = await work.PutAsync("/options/approval", ServerFixture.Body(new { value = "full" }));
        var mode = await work.PutAsync("/options/mode", ServerFixture.Body(new { value = "plan" }));
        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var refused = await fixture.Http.PutAsync("/options/prompt_set", ServerFixture.Body(new { value = "default" }));

        Assert.Equal(HttpStatusCode.Forbidden, approval.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mode.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Finish the current turn", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
    }

    [Fact]
    public async Task SessionCategory_RequiresAdminAndRespectsExternalLocks()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        var store = new SessionStore(new CrystalHome(fixture.Home));
        store.Save(new SessionDocument
        {
            Id = "saved", Workspace = fixture.Workspace, Source = "run",
            Items = [new SessionItemDocument { Kind = "message", Role = "user", Text = "task" }]
        });
        const string path = "/sessions/saved/category";
        var issued = await fixture.PostAsync(fixture.Http, "/auth/tokens", new { scope = "operate" });
        using var work = fixture.Client("work", issued.GetProperty("token").GetString());
        var body = new { category = "archived" };
        Assert.Equal(HttpStatusCode.Forbidden, (await work.PutAsync(path, ServerFixture.Body(body))).StatusCode);
        Assert.True(store.TryLock("saved", out var held));
        using (held)
        {
            var list = await fixture.GetAsync(fixture.Http, "/sessions?category=automation");
            Assert.True(Assert.Single(list.GetProperty("sessions").EnumerateArray()).GetProperty("open").GetBoolean());
            Assert.Equal(HttpStatusCode.Conflict, (await fixture.Http.PutAsync(path, ServerFixture.Body(body))).StatusCode);
        }

        await PutAsync(fixture, fixture.Http, path, body);
        Assert.True(store.TrySummarize("saved", out var summary));
        Assert.Equal(SessionCategory.Archived, summary.Category);
        Assert.Equal(SessionCategory.Automation, summary.DefaultCategory);
    }

    [Fact]
    public async Task SessionCategory_FiltersMovesAndResetsTheCurrentSession()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("done")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "test categories" });
        await events.WaitForAsync("turn.finished");
        var sessions = await fixture.GetAsync(fixture.Http, "/sessions?category=interactive");
        var id = sessions.GetProperty("sessions")[0].GetProperty("id").GetString();
        var path = $"/sessions/{id}/category";
        await PutAsync(fixture, fixture.Http, path, new { category = "archived" });
        var archived = await fixture.GetAsync(fixture.Http, "/sessions?category=archived");
        var saved = Assert.Single(archived.GetProperty("sessions").EnumerateArray());
        Assert.True(saved.GetProperty("current").GetBoolean());
        Assert.Equal("interactive", saved.GetProperty("defaultCategory").GetString());
        Assert.Equal("archived", saved.GetProperty("category").GetString());
        await PutAsync(fixture, fixture.Http, path, new { category = (string?)null });
        var empty = await fixture.GetAsync(fixture.Http, "/sessions?category=archived");
        Assert.Empty(empty.GetProperty("sessions").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Http.GetAsync("/sessions?category=oops")).StatusCode);
        var invalid = await fixture.Http.PutAsync(path, ServerFixture.Body(new { category = "invalid" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    private static async Task<JsonElement> PutAsync(ServerFixture fixture, HttpClient http, string path, object body)
    {
        var response = await http.PutAsync(path, ServerFixture.Body(body));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, (int)response.StatusCode + ": " + text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonElement Option(JsonElement result, string id) =>
        result.GetProperty("options").EnumerateArray().Single(option => option.GetProperty("id").GetString() == id);

    [Fact]
    public async Task Queries_NeedTheObserveScope()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        using var none = new HttpClient { BaseAddress = fixture.Http.BaseAddress };

        var refused = await none.GetAsync("/models");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task BackgroundOutput_StreamsAndRemainsQueryable()
    {
        var model = new ScriptedModel(false,
            ToolRound("call-1", "bash_start", """{"command":"printf served"}"""), TextRound("done"));
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "run it" });
        var opened = await events.WaitForAsync("interaction.opened");
        var id = opened.GetProperty("data").GetProperty("interaction").GetProperty("id").GetString();
        await fixture.PostAsync(fixture.Http, "/interactions/" + id, new { choice = "once" });

        var change = await events.WaitForAsync("bash.task", item =>
            item.GetProperty("data").GetProperty("text").GetString() == "served");
        var task = change.GetProperty("data").GetProperty("task");
        Assert.Equal(6, task.GetProperty("logEndOffset").GetInt32());
        var log = await fixture.GetAsync(fixture.Http, "/tasks/" + task.GetProperty("id").GetString() + "/logs");
        Assert.Equal("served", log.GetProperty("text").GetString());
        await events.WaitForAsync("bash.task", item =>
            item.GetProperty("data").GetProperty("task").GetProperty("status").GetString() == "exited");
    }

    [Fact]
    public async Task Approval_IsAnsweredByAClientAndRunsTheTool()
    {
        var model = new ScriptedModel(false, ToolRound("call-1", "bash", """{"command":"echo served"}"""), TextRound("done"));
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "run it" });
        var opened = await events.WaitForAsync("interaction.opened");
        var interaction = opened.GetProperty("data").GetProperty("interaction");
        Assert.Equal("approval", interaction.GetProperty("kind").GetString());
        var payload = interaction.GetProperty("payload");
        Assert.Equal("bash", payload.GetProperty("call").GetProperty("name").GetString());
        Assert.Contains("deny", payload.GetProperty("choices").EnumerateArray().Select(static value => value.GetString()));
        var id = interaction.GetProperty("id").GetString();

        var invalid = await fixture.Http.PostAsync("/interactions/" + id, ServerFixture.Body(new { choice = "maybe" }));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await fixture.PostAsync(fixture.Http, "/interactions/" + id, new { choice = "once" });
        var late = await fixture.Http.PostAsync("/interactions/" + id, ServerFixture.Body(new { choice = "deny" }));
        var results = await events.WaitForAsync("tools.results");
        await events.WaitForAsync("turn.finished");

        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        var result = results.GetProperty("data").GetProperty("results")[0];
        Assert.Equal("success", result.GetProperty("status").GetString());
        Assert.Contains("served", result.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Contains("interaction.resolved", events.Types());
    }

    [Theory]
    [InlineData("direct", """{"choice":"deny"}""", null)]
    [InlineData("direct", """{"choice":"deny","reason":null}""", null)]
    [InlineData("direct", """{"choice":"deny","reason":" \t "}""", null)]
    [InlineData("direct", """{"choice":"deny","reason":"  Keep App.cs unchanged.  "}""", "Keep App.cs unchanged.")]
    [InlineData("primary", """{"choice":"deny","reason":"Keep App.cs unchanged."}""", "Keep App.cs unchanged.")]
    [InlineData("extended", """{"choice":"deny","reason":"Keep App.cs unchanged."}""", "Keep App.cs unchanged.")]
    [InlineData("failed", """{"choice":"deny","reason":"Keep App.cs unchanged."}""", "Keep App.cs unchanged.")]
    public async Task Approval_DenialAcceptsAnOptionalReason(string prompt, string answerJson, string? reason)
    {
        const string allow = """{"outcome":"allow","risk_level":"low","user_authorization":"high","rationale":"Requested."}""";
        const string ask = """{"outcome":"ask","risk_level":"medium","user_authorization":"low","rationale":"Needs input."}""";
        var model = new ScriptedModel(false,
            ToolRound("call-1", "write", """{"path":"App.cs","contents":"unexpected"}"""), TextRound("done"))
        {
            CompletionTexts = prompt switch
            {
                "primary" => [ask],
                "extended" => [allow, ask],
                "failed" => ["Unusable reviewer response."],
                _ => []
            }
        };
        await using var fixture = await ServerFixture.StartAsync(model, options: options => options with
        {
            Approval = prompt == "direct" ? "default" : "audit",
            Topic = "off",
            ExtendedApprovalProvider = prompt == "extended" ? options.Provider : null,
            ExtendedApprovalModelId = prompt == "extended" ? options.Model : null
        });
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "Propose a change to App.cs." });
        var opened = await events.WaitForAsync("interaction.opened");
        var interaction = opened.GetProperty("data").GetProperty("interaction");
        Assert.Equal("approval", interaction.GetProperty("kind").GetString());
        var payload = interaction.GetProperty("payload");
        if (prompt != "direct")
        {
            var verdict = payload.GetProperty(prompt == "extended" ? "extendedReview" : "review");
            Assert.Equal("ask", verdict.GetProperty("outcome").GetString());
        }

        if (prompt == "failed")
        {
            var failure = await events.WaitForAsync("approval.decision",
                item => item.GetProperty("data").GetProperty("stage").GetString() == "primary");
            Assert.Equal("review_failed", failure.GetProperty("data").GetProperty("reason").GetString());
        }

        var route = "/interactions/" + interaction.GetProperty("id").GetString();
        using var wrongType = await fixture.Http.PostAsync(route, ServerFixture.Body(new { choice = "deny", reason = 42 }));
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);
        using var malformed = new StringContent(
            """{"choice":"deny","reason":"\uD800"}""", Encoding.UTF8, "application/json");
        using var invalidText = await fixture.Http.PostAsync(route, malformed);
        Assert.Equal(HttpStatusCode.BadRequest, invalidText.StatusCode);
        using var answer = JsonDocument.Parse(answerJson);
        var response = await fixture.PostAsync(fixture.Http, route, answer.RootElement);
        Assert.True(response.GetProperty("resolved").GetBoolean());

        var resolved = await events.WaitForAsync("interaction.resolved");
        Assert.False(resolved.GetProperty("data").TryGetProperty("reason", out _));
        var decision = await events.WaitForAsync("approval.decision",
            item => item.GetProperty("data").GetProperty("stage").GetString() == "operator");
        Assert.Equal("operator_choice", decision.GetProperty("data").GetProperty("reason").GetString());
        var results = await events.WaitForAsync("tools.results");
        await events.WaitForAsync("turn.finished");

        var result = results.GetProperty("data").GetProperty("results")[0];
        var text = "The user declined this action. Do not retry the same call. Change the approach or ask the user.";
        Assert.Equal(ToolResultStatus.Failure.Value, result.GetProperty("status").GetString());
        Assert.Equal(reason is null ? text : text + "\nReason from the user: " + reason,
            result.GetProperty("text").GetString());
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "App.cs")));
    }

    [Fact]
    public async Task Question_TakesLabelsAndRejectsUnofferedOnes()
    {
        var question = """
            {"questions":[{"header":"Pick","question":"Which?","options":[{"label":"A","description":"a"},{"label":"B","description":"b"}],"custom":false}]}
            """;
        var model = new ScriptedModel(false, ToolRound("q-1", "question", question), TextRound("thanks"));
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "ask me" });
        var opened = await events.WaitForAsync("interaction.opened");
        var id = opened.GetProperty("data").GetProperty("interaction").GetProperty("id").GetString();
        var wrong = await fixture.Http.PostAsync("/interactions/" + id, ServerFixture.Body(new { answers = new[] { new[] { "C" } } }));
        await fixture.PostAsync(fixture.Http, "/interactions/" + id, new { answers = new[] { new[] { "B" } } });
        var results = await events.WaitForAsync("tools.results");

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("B", results.GetProperty("data").GetProperty("results")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Trust_IsAskedBeforeTheSessionOpens()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false), trusted: false);
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var opened = await events.WaitForAsync("interaction.opened");
        var health = await fixture.GetAsync(fixture.Http, "/health");
        Assert.Equal("awaiting_operator", health.GetProperty("state").GetString());

        var interaction = opened.GetProperty("data").GetProperty("interaction");
        Assert.Equal("trust", interaction.GetProperty("kind").GetString());
        await fixture.PostAsync(fixture.Http, "/interactions/" + interaction.GetProperty("id").GetString(), new { trust = true });
        await fixture.WaitReadyAsync();

        var ready = await fixture.GetAsync(fixture.Http, "/health");
        Assert.Equal("ready", ready.GetProperty("state").GetString());
    }

    [Fact]
    public async Task TrustDeclined_EndsTheServerWithAnError()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false), trusted: false);
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var opened = await events.WaitForAsync("interaction.opened");

        await fixture.PostAsync(fixture.Http, "/interactions/" + opened.GetProperty("data").GetProperty("interaction").GetProperty("id").GetString(), new { trust = false });

        Assert.Equal(1, await fixture.ExitAsync());
        Assert.Contains("declined", fixture.Error, StringComparison.Ordinal);
        var stopped = StoppedLine(fixture);
        Assert.Equal(1, stopped.GetProperty("exitCode").GetInt32());
        Assert.Equal("failed", stopped.GetProperty("reason").GetString());
        Assert.Contains("declined", stopped.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, stopped.GetProperty("sessionId").ValueKind);
    }

    [Fact]
    public async Task Interrupt_StopsARunningTurnAndQueueFollowsUp()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var queued = await fixture.PostAsync(fixture.Http, "/input", new { text = "later" });
        await events.WaitForAsync("queue.changed", value => value.GetProperty("data").GetProperty("items").GetArrayLength() == 1);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "last" });
        await events.WaitForAsync("queue.changed", value => value.GetProperty("data").GetProperty("items").GetArrayLength() == 2);
        var interrupted = await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        var finished = await events.WaitForAsync("turn.finished");

        Assert.True(queued.GetProperty("turnActive").GetBoolean());
        Assert.True(interrupted.GetProperty("interrupted").GetBoolean());
        Assert.Equal("interrupted", finished.GetProperty("data").GetProperty("reason").GetString());
        var later = await events.WaitForAsync("message.sent", value => value.GetProperty("data").GetProperty("text").GetString() == "later");
        await events.WaitForAsync("turn.started", value => value.GetProperty("seq").GetInt64() > later.GetProperty("seq").GetInt64());
        var followUpInterrupt = await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        Assert.True(followUpInterrupt.GetProperty("interrupted").GetBoolean());
        await events.WaitForAsync("message.sent", value => value.GetProperty("data").GetProperty("text").GetString() == "last");
    }

    [Fact]
    public async Task QueueRetract_ReturnsTheNewestFollowUpWithLiteralText()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        var idle = await fixture.PostAsync(fixture.Http, "/queue/retract", new { });
        Assert.False(idle.GetProperty("retracted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, idle.GetProperty("text").ValueKind);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "first" });
        const string marked = "see [Image #3]";
        await fixture.PostAsync(fixture.Http, "/input", new { text = marked });
        var queued = await events.WaitForAsync(
            "queue.changed",
            value => value.GetProperty("data").GetProperty("items").GetArrayLength() == 2);

        var retractRequest = new { clientRequestId = "retract-newest" };
        var retracted = await fixture.PostAsync(fixture.Http, "/queue/retract", retractRequest);
        var retry = await fixture.PostAsync(fixture.Http, "/queue/retract", retractRequest);
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");

        Assert.Equal("see [Image #3]", queued.GetProperty("data").GetProperty("items")[1].GetProperty("text").GetString());
        Assert.True(retracted.GetProperty("retracted").GetBoolean());
        Assert.Equal(marked, retracted.GetProperty("text").GetString());
        Assert.Equal(retracted.GetRawText(), retry.GetRawText());
        Assert.Equal("first", Assert.Single(snapshot.GetProperty("queue").EnumerateArray()).GetProperty("text").GetString());
        Assert.True(snapshot.GetProperty("turnActive").GetBoolean());
        Assert.DoesNotContain("turn.finished", events.Types());

        var older = await fixture.PostAsync(fixture.Http, "/queue/retract", new { });
        var emptyQueue = await fixture.GetAsync(fixture.Http, "/snapshot");
        var done = await fixture.PostAsync(fixture.Http, "/queue/retract", new { });

        Assert.True(older.GetProperty("retracted").GetBoolean());
        Assert.Equal("first", older.GetProperty("text").GetString());
        Assert.Empty(emptyQueue.GetProperty("queue").EnumerateArray());
        Assert.False(done.GetProperty("retracted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("text").ValueKind);

        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        await events.WaitForAsync("turn.finished");
    }

    [Fact]
    public async Task Input_DuringATurnReportsPendingSettingsAndRefusals()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var plan = await fixture.PostAsync(fixture.Http, "/input", new { text = "/approval edit" });
        var primary = await fixture.PostAsync(fixture.Http, "/input", new { text = "/approval extended primary off" });
        var web = await fixture.PostAsync(fixture.Http, "/input", new { text = "/web off" });
        var refused = await fixture.PostAsync(fixture.Http, "/input", new { text = "/cd .." });
        var mode = await fixture.PostAsync(fixture.Http, "/mode", new { action = "set", name = "plan" });
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");

        Assert.True(plan.GetProperty("accepted").GetBoolean());
        Assert.True(plan.GetProperty("pending").GetBoolean());
        Assert.True(primary.GetProperty("accepted").GetBoolean());
        Assert.True(primary.GetProperty("pending").GetBoolean());
        Assert.True(web.GetProperty("accepted").GetBoolean());
        Assert.True(web.GetProperty("pending").GetBoolean());
        Assert.Equal(JsonValueKind.Null, plan.GetProperty("error").ValueKind);
        Assert.False(refused.GetProperty("accepted").GetBoolean());
        Assert.Contains("Finish the current turn", refused.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal("work", mode.GetProperty("mode").GetString());
        Assert.Equal("plan", mode.GetProperty("pending").GetProperty("mode").GetString());
        var chrome = snapshot.GetProperty("chrome");
        Assert.Equal("default", chrome.GetProperty("approval").GetString());
        Assert.Equal("edit", chrome.GetProperty("pending").GetProperty("approval").GetString());
        Assert.False(chrome.GetProperty("pending").GetProperty("extendedApprovalPrimary").GetBoolean());
        Assert.False(chrome.GetProperty("pending").GetProperty("webTools").GetProperty("enabled").GetBoolean());
        Assert.Equal("plan", chrome.GetProperty("pending").GetProperty("mode").GetString());

        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        await events.WaitForAsync("chrome.changed", value =>
            value.GetProperty("data").GetProperty("chrome").GetProperty("approval").GetString() == "edit"
            && value.GetProperty("data").GetProperty("chrome").GetProperty("mode").GetString() == "plan"
            && !value.GetProperty("data").GetProperty("chrome").GetProperty("pending").EnumerateObject().Any());
    }

    [Fact]
    public async Task Recall_ReturnsTheMessageToItsSender()
    {
        var model = new ScriptedModel(true) { Silent = true };
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var alice = fixture.Client("alice");
        using var events = await fixture.OpenEventsAsync(alice);

        await fixture.PostAsync(alice, "/input", new { text = "oops" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var recalled = await fixture.PostAsync(alice, "/recall", new { });

        Assert.True(recalled.GetProperty("recalled").GetBoolean());
        var message = await events.WaitForAsync("message.recalled");
        Assert.Equal("alice", message.GetProperty("origin").GetString());
        Assert.Equal("oops", message.GetProperty("data").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task PromptAttachmentCommands_SendStructuredReportsOnlyToTheOrigin()
    {
        var model = new ScriptedModel(false);
        await using var fixture = await ServerFixture.StartAsync(model, prepare: (home, workspace) =>
        {
            var homeCopy = Directory.CreateDirectory(Path.Combine(home.PromptAttachmentsDirectory, "rules"));
            File.WriteAllText(Path.Combine(homeCopy.FullName, "prompt.json"), """{"enabled":true}""");
            File.WriteAllText(Path.Combine(homeCopy.FullName, "work.md"), "Home text");
            var workspaceCopy = Directory.CreateDirectory(Path.Combine(workspace, ".crystal", "prompt-attachments", "rules"));
            File.WriteAllText(Path.Combine(workspaceCopy.FullName, "prompt.json"), """{"enabled":false,"description":"Workspace rules"}""");
            File.WriteAllText(Path.Combine(workspaceCopy.FullName, "work.md"), "Workspace text");
        });
        await fixture.WaitReadyAsync();
        using var alice = fixture.Client("alice");
        using var aliceEvents = await fixture.OpenEventsAsync(alice);
        using var bob = fixture.Client("bob");
        using var bobEvents = await fixture.OpenEventsAsync(bob);

        await fixture.PostAsync(alice, "/input", new { text = "/promptattach" });
        var listed = await aliceEvents.WaitForAsync("report.document");
        Assert.Equal("alice", listed.GetProperty("origin").GetString());
        var document = listed.GetProperty("data").GetProperty("document");
        Assert.Equal("Prompt Attachments", document.GetProperty("title").GetString());
        var table = document.GetProperty("blocks")[1];
        Assert.Equal("table", table.GetProperty("type").GetString());
        Assert.Equal(["#", "Name", "State", "Source"],
            table.GetProperty("columns").EnumerateArray().Select(cell => cell.GetString()));
        Assert.Equal(["-", "rules", "Disabled", "Workspace"],
            Assert.Single(table.GetProperty("rows").EnumerateArray()).EnumerateArray().Select(cell => cell.GetString()));
        Assert.Equal(["rules", "Workspace rules"], document.GetProperty("blocks")[2].GetProperty("rows")[0]
            .EnumerateArray().Select(cell => cell.GetString()));

        await fixture.PostAsync(alice, "/input", new { text = "/promptattach enable rules" });
        var changed = await aliceEvents.WaitForAsync("report.document", entry =>
            entry.GetProperty("data").GetProperty("document").GetProperty("blocks")[0].GetProperty("type").GetString() == "paragraph");
        Assert.Equal("alice", changed.GetProperty("origin").GetString());
        var blocks = changed.GetProperty("data").GetProperty("document").GetProperty("blocks");
        Assert.Equal("Enabled 'rules'.", blocks[0].GetProperty("lines")[0].GetString());
        Assert.Equal(["1", "rules", "Active", "Workspace"],
            blocks[2].GetProperty("rows")[0].EnumerateArray().Select(cell => cell.GetString()));

        var manifest = Path.Combine(fixture.Workspace, ".crystal", "prompt-attachments", "rules", "prompt.json");
        await File.WriteAllTextAsync(manifest, """{"enabled":false}""");
        var reload = await fixture.PostAsync(alice, "/input", new { text = "/promptattach reload" });
        Assert.True(reload.GetProperty("accepted").GetBoolean());
        var reloaded = await aliceEvents.WaitForAsync("report.document", entry =>
        {
            var first = entry.GetProperty("data").GetProperty("document").GetProperty("blocks")[0];
            return first.GetProperty("type").GetString() == "paragraph" && first.GetProperty("lines")[0].GetString() == "Prompts reloaded.";
        });
        Assert.Equal("alice", reloaded.GetProperty("origin").GetString());
        Assert.Equal(["-", "rules", "Disabled", "Workspace"], reloaded.GetProperty("data").GetProperty("document")
            .GetProperty("blocks")[2].GetProperty("rows")[0].EnumerateArray().Select(cell => cell.GetString()));

        await fixture.PostAsync(bob, "/input", new { text = "/help" });
        await bobEvents.WaitForAsync("report.help");
        Assert.DoesNotContain("report.document", bobEvents.Types());
    }

    [Fact]
    public async Task QuickInput_ListsReportsErrorsAndSendsNamesWithSpaces()
    {
        const string body = "  Review the diff\r\ncarefully\n";
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false), prepare: (home, _) =>
        {
            Directory.CreateDirectory(home.ShortcutsDirectory);
            File.WriteAllText(Path.Combine(home.ShortcutsDirectory, "review my diff.md"), body);
            File.WriteAllText(Path.Combine(home.ShortcutsDirectory, "invalid.md"), "");
        });
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var listed = await fixture.PostAsync(fixture.Http, "/input", new { text = "/quick list" });
        Assert.True(listed.GetProperty("accepted").GetBoolean());
        var report = await events.WaitForAsync("report.document");
        Assert.Contains("review my diff", report.ToString(), StringComparison.Ordinal);
        Assert.Contains("Prompt is empty", report.ToString(), StringComparison.Ordinal);
        foreach (var command in new[] { "/quick send", "/quick list extra", "/quick send missing", "/shortcuts send invalid" })
        {
            var refused = await fixture.PostAsync(fixture.Http, "/input", new { text = command });
            Assert.False(refused.GetProperty("accepted").GetBoolean());
            Assert.False(string.IsNullOrEmpty(refused.GetProperty("error").GetString()));
        }

        await fixture.PostAsync(fixture.Http, "/input", new { text = "/shortcuts send review my diff" });
        var sent = await events.WaitForAsync("message.sent");
        Assert.Equal(body, sent.GetProperty("data").GetProperty("text").GetString());
    }

    [Fact]
    public async Task QuickInput_QueuesWithoutInterruptingTheRunningTurn()
    {
        var model = new ScriptedModel(true);
        const string body = "  Follow up\n";
        await using var fixture = await ServerFixture.StartAsync(model, prepare: (home, _) =>
        {
            Directory.CreateDirectory(home.ShortcutsDirectory);
            File.WriteAllText(Path.Combine(home.ShortcutsDirectory, "later.md"), body);
        });
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var accepted = await fixture.PostAsync(fixture.Http, "/input", new { text = "/quick send later" });
        Assert.True(accepted.GetProperty("accepted").GetBoolean());
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.Equal(body, Assert.Single(snapshot.GetProperty("queue").EnumerateArray()).GetProperty("text").GetString());
        Assert.DoesNotContain("turn.finished", events.Types());
        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        await events.WaitForAsync("message.sent", value => value.GetProperty("data").GetProperty("text").GetString() == body);
    }

    [Fact]
    public async Task QuickPrompt_SendsTheTemplate()
    {
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false, TextRound("reviewed")),
            prepare: (home, _) =>
            {
                Directory.CreateDirectory(home.ShortcutsDirectory);
                File.WriteAllText(Path.Combine(home.ShortcutsDirectory, "review.md"), "Review the diff");
            });
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        var catalog = await fixture.GetAsync(fixture.Http, "/quick-prompts");
        Assert.Equal("review", catalog.GetProperty("prompts")[0].GetProperty("name").GetString());
        await fixture.PostAsync(fixture.Http, "/quick-prompts/review/send", new { });
        var sent = await events.WaitForAsync("message.sent");
        var missing = await fixture.Http.PostAsync("/quick-prompts/missing/send", ServerFixture.Body(new { }));

        Assert.Equal("Review the diff", sent.GetProperty("data").GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Export_ReturnsADownload()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("exported text")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        await events.WaitForAsync("turn.finished");

        var response = await fixture.Http.GetAsync("/export?format=markdown");

        response.EnsureSuccessStatusCode();
        Assert.Equal("text/markdown", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString() ?? response.Headers.ToString(), StringComparison.Ordinal);
        Assert.Contains("exported text", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Images_AreRefusedForATextModelAndUnknownNumbers()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();

        var upload = await fixture.Http.PostAsync("/resources/image", new ByteArrayContent([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0]));
        var missing = await fixture.Http.GetAsync("/resources/image/7");
        using var legacy = await fixture.Http.GetAsync("/images/7");

        Assert.Equal(HttpStatusCode.NotFound, legacy.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        Assert.Contains("do not support image input", await upload.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Image_SettingsPreserveTheDraftAndTheImageReachesTheModel()
    {
        var vision = new VisionModel();
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "eyes" },
            prepare: (home, _) => File.WriteAllText(
                Path.Combine(home.Root, "providers.json"),
                """
                {
                  "seen": {
                    "protocol": "ollama",
                    "baseUri": "http://127.0.0.1:9/",
                    "models": {
                      "eyes": { "contextWindow": 8192, "imageInput": true },
                      "other": { "contextWindow": 8192, "imageInput": true },
                      "text": { "contextWindow": 8192 }
                    }
                  }
                }
                """));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        using var attachCommand = await fixture.Http.PostAsync("/input", ServerFixture.Body(new { text = "/attach sample.png" }));
        Assert.Equal(HttpStatusCode.BadRequest, attachCommand.StatusCode);

        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0];

        var attached = await ServerFixture.ReadJsonAsync(await fixture.Http.PostAsync("/resources/image", new ByteArrayContent(png)));
        var number = attached.GetProperty("number").GetInt32();
        var route = $"/resources/image/{number}";
        var removed = await ServerFixture.ReadJsonAsync(await fixture.Http.PostAsync("/resources/image", new ByteArrayContent(png)));
        await PutAsync(fixture, fixture.Http, "/draft", new { content = new[] { Attachment("image", number) } });
        using var discarded = await fixture.Http.GetAsync($"/resources/image/{removed.GetProperty("number").GetInt32()}");
        Assert.Equal(HttpStatusCode.NotFound, discarded.StatusCode);

        var directMode = await fixture.PostAsync(fixture.Http, "/mode", new { action = "set", name = "plan" });
        Assert.Equal("plan", directMode.GetProperty("mode").GetString());
        Assert.Equal(png, await fixture.Http.GetByteArrayAsync(route));
        var slashMode = await fixture.PostAsync(fixture.Http, "/input", new { text = "/mode work" });
        Assert.True(slashMode.GetProperty("accepted").GetBoolean());
        Assert.Equal(png, await fixture.Http.GetByteArrayAsync(route));
        var optionMode = await PutAsync(fixture, fixture.Http, "/options/mode", new { value = "plan" });
        Assert.Equal("plan", Option(optionMode, "mode").GetProperty("current").GetString());
        Assert.Equal(png, await fixture.Http.GetByteArrayAsync(route));

        var textModel = await fixture.PostAsync(fixture.Http, "/input", new { text = "/model seen text" });
        Assert.True(textModel.GetProperty("accepted").GetBoolean());
        var refused = await fixture.PostAsync(fixture.Http, "/input", new { content = Parts("what is this ", "image", number) });
        Assert.False(refused.GetProperty("accepted").GetBoolean());
        Assert.Contains("do not support image input", refused.GetProperty("error").GetString());
        Assert.Equal(png, await fixture.Http.GetByteArrayAsync(route));

        var visionModel = await fixture.PostAsync(fixture.Http, "/input", new { text = "/model seen other" });
        Assert.True(visionModel.GetProperty("accepted").GetBoolean());
        Assert.Equal(png, await fixture.Http.GetByteArrayAsync(route));
        var submitted = await fixture.PostAsync(fixture.Http, "/input", new { content = Parts("what is this ", "image", number) });
        Assert.True(submitted.GetProperty("accepted").GetBoolean());
        var sent = await events.WaitForAsync("message.sent");
        await events.WaitForAsync("turn.finished");

        Assert.Equal("what is this ", sent.GetProperty("data").GetProperty("text").GetString());
        var reference = sent.GetProperty("data").GetProperty("content")[1];
        Assert.Equal("image", reference.GetProperty("kind").GetString());
        Assert.Equal(number, reference.GetProperty("number").GetInt32());
        Assert.Contains(
            Assert.Single(vision.Requests).Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>().SelectMany(static message => message.Contents),
            content => content is Crystal.Multimodal.ImageContent);
    }

    [Fact]
    public async Task ResourceUpload_RestoresBytesAndTypedHistoryAfterResume()
    {
        var vision = new VisionModel();
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "files" },
            prepare: (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """
                { "seen": { "protocol": "ollama", "baseUri": "http://127.0.0.1:9/",
                  "models": { "files": { "contextWindow": 8192, "fileInput": true } } } }
                """));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var bytes = "%PDF-1.7"u8.ToArray();
        var attached = await ServerFixture.ReadJsonAsync(
            await fixture.Http.PostAsync("/resources/document?name=sample.pdf", new ByteArrayContent(bytes)));
        Assert.Equal("document", attached.GetProperty("kind").GetString());
        Assert.False(attached.TryGetProperty("marker", out _));
        Assert.False(attached.TryGetProperty("trustedMarker", out _));
        Assert.Equal(1, attached.GetProperty("number").GetInt32());
        Assert.Equal("application/pdf", attached.GetProperty("mimeType").GetString());
        using var other = fixture.Client("other-client");
        using var preview = await other.GetAsync("/resources/document/1");
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
        Assert.Equal(bytes, await fixture.Http.GetByteArrayAsync("/resources/document/1"));
        var foreign = await fixture.PostAsync(other, "/input", new { content = new[] { Attachment("document", 1) } });
        Assert.False(foreign.GetProperty("accepted").GetBoolean());

        var submitted = await fixture.PostAsync(fixture.Http, "/input",
            new { content = new object[] { new { type = "text", text = "read " }, Attachment("document", 1),
                new { type = "text", text = " then explain [Document #1]" } } });
        Assert.True(submitted.GetProperty("accepted").GetBoolean());
        var sent = (await events.WaitForAsync("message.sent")).GetProperty("data");
        await events.WaitForAsync("turn.finished");
        Assert.Equal("read  then explain [Document #1]", sent.GetProperty("text").GetString());
        var parts = sent.GetProperty("content");
        Assert.Equal(new[] { "text", "attachment", "text" }, parts.EnumerateArray().Select(part => part.GetProperty("type").GetString()));
        var reference = parts[1];
        Assert.Equal("document", reference.GetProperty("kind").GetString());
        Assert.Equal(1, reference.GetProperty("number").GetInt32());
        var file = Assert.Single(Assert.Single(vision.Requests).Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<Crystal.Multimodal.FileContent>());
        Assert.Equal(bytes, Assert.IsType<Crystal.Media.InlineMediaSource>(file.File.Source).Data.ToArray());

        var replay = await fixture.PostAsync(fixture.Http, "/input", new { content = new[] { Attachment("document", 1) } });
        Assert.False(replay.GetProperty("accepted").GetBoolean());

        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        var sessionId = snapshot.GetProperty("sessionId").GetString();
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/clear" });
        using var cleared = await fixture.Http.GetAsync("/resources/document/1");
        Assert.Equal(HttpStatusCode.NotFound, cleared.StatusCode);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/resume " + sessionId });
        await events.WaitForAsync("conversation.replayed");

        using var download = await fixture.Http.GetAsync("/resources/document/1");
        download.EnsureSuccessStatusCode();
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("sample.pdf", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
        var restored = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.Contains(restored.GetProperty("conversation").EnumerateArray(),
            item => item.TryGetProperty("content", out var restoredParts)
                && restoredParts.GetArrayLength() == 3
                && restoredParts[1].GetProperty("number").GetInt32() == 1);
        using var wrongKind = await fixture.Http.GetAsync("/resources/audio/1");
        Assert.Equal(HttpStatusCode.NotFound, wrongKind.StatusCode);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "What did I attach?" });
        var followUp = await events.WaitForAsync("message.sent",
            value => value.GetProperty("data").GetProperty("text").GetString() == "What did I attach?");
        var followUpSequence = followUp.GetProperty("seq").GetInt64();
        await events.WaitForAsync("turn.finished",
            value => value.GetProperty("seq").GetInt64() > followUpSequence);
        Assert.Equal(2, vision.Requests.Count);
        var restoredFile = Assert.Single(vision.Requests[1].Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<Crystal.Multimodal.FileContent>());
        Assert.Equal("sample.pdf", restoredFile.File.FileName);
        Assert.Equal(bytes, Assert.IsType<Crystal.Media.InlineMediaSource>(restoredFile.File.Source).Data.ToArray());

        var next = await ServerFixture.ReadJsonAsync(
            await fixture.Http.PostAsync("/resources/document", new ByteArrayContent(bytes)));
        Assert.Equal(2, next.GetProperty("number").GetInt32());

        var exported = await fixture.GetAsync(fixture.Http, "/export?format=json");
        var exportedAttachment = Assert.Single(exported.GetProperty("session").GetProperty("attachments").EnumerateArray());
        Assert.Equal("document", exportedAttachment.GetProperty("kind").GetString());
        Assert.Equal(bytes, exportedAttachment.GetProperty("data").GetBytesFromBase64());
        var forked = await fixture.PostAsync(fixture.Http, "/input", new { text = "/fork" });
        Assert.True(forked.GetProperty("accepted").GetBoolean());
        Assert.Equal(bytes, await fixture.Http.GetByteArrayAsync("/resources/document/1"));
        var forkSnapshot = await fixture.GetAsync(fixture.Http, "/snapshot");
        Assert.NotEqual(sessionId, forkSnapshot.GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task LargeDocument_StagesThroughKestrelAndPublishesUploadingActivity()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vision = new VisionModel { MaximumUploadBytes = 50_000_000, BeforeFirstResponse = release.Task };
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "files" },
            prepare: (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """{"seen":{"protocol":"ollama","baseUri":"http://127.0.0.1:9/","models":{"files":{"contextWindow":8192,"fileInput":true}}}}"""));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var bytes = new byte[21 * 1024 * 1024];
        "%PDF-1.7"u8.CopyTo(bytes);
        using var upload = await fixture.Http.PostAsync("/resources/document?name=large.pdf", new ByteArrayContent(bytes));
        upload.EnsureSuccessStatusCode();
        var staged = await ServerFixture.ReadJsonAsync(upload);
        var number = staged.GetProperty("number").GetInt32();
        var accepted = await fixture.PostAsync(fixture.Http, "/input", new { content = Parts("read ", "document", number) });
        Assert.True(accepted.GetProperty("accepted").GetBoolean());
        try
        {
            await events.WaitForAsync("activity.changed", static value =>
                value.GetProperty("data").GetProperty("activity").GetString() == "uploading");
            Assert.Equal("uploading", (await fixture.GetAsync(fixture.Http, "/snapshot")).GetProperty("activity").GetString());
        }
        finally
        {
            release.TrySetResult();
        }

        await events.WaitForAsync("activity.changed", static value =>
            value.GetProperty("data").GetProperty("activity").GetString() == "waiting_for_model");
        await events.WaitForAsync("turn.finished");
        Assert.Equal("idle", (await fixture.GetAsync(fixture.Http, "/snapshot")).GetProperty("activity").GetString());
        var downloaded = await fixture.Http.GetByteArrayAsync($"/resources/document/{number}");
        Assert.True(bytes.AsSpan().SequenceEqual(downloaded));
    }

    [Fact]
    public async Task QueuedAttachments_RejectAnOversizedAdditionWithoutLosingAcceptedPrompts()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vision = new VisionModel { BeforeFirstResponse = release.Task };
        await using var fixture = await ServerFixture.StartAsync(
            new ScriptedModel(false) { Vision = vision },
            options: launch => launch with { Provider = "seen", Model = "files" },
            prepare: (home, _) => File.WriteAllText(Path.Combine(home.Root, "providers.json"),
                """
                { "seen": { "protocol": "ollama", "baseUri": "http://127.0.0.1:9/",
                  "models": { "files": { "contextWindow": 8192, "fileInput": true } } } }
                """));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "first turn" });
        await events.WaitForAsync("turn.started");

        var bytes = new byte[11 * 1024 * 1024];
        "%PDF-1.7"u8.CopyTo(bytes);
        var first = await ServerFixture.ReadJsonAsync(
            await fixture.Http.PostAsync("/resources/document", new ByteArrayContent(bytes)));
        var accepted = await fixture.PostAsync(fixture.Http, "/input",
            new { content = Parts("keep ", "document", first.GetProperty("number").GetInt32()) });
        var second = await ServerFixture.ReadJsonAsync(
            await fixture.Http.PostAsync("/resources/document", new ByteArrayContent(bytes)));
        var refused = await fixture.PostAsync(fixture.Http, "/input",
            new { content = Parts("would overflow ", "document", second.GetProperty("number").GetInt32()) });
        release.TrySetResult();

        Assert.True(accepted.GetProperty("accepted").GetBoolean());
        Assert.False(refused.GetProperty("accepted").GetBoolean());
        Assert.Contains("20 MiB", refused.GetProperty("error").GetString(), StringComparison.Ordinal);
        var sent = await events.WaitForAsync("message.sent",
            value => value.GetProperty("data").GetProperty("text").GetString() == "keep ");
        await events.WaitForAsync("turn.finished",
            value => value.GetProperty("seq").GetInt64() > sent.GetProperty("seq").GetInt64());
        var request = vision.Requests[1];
        Assert.Single(request.Items.OfType<Crystal.Multimodal.Chat.MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<Crystal.Multimodal.FileContent>());
    }

    [Fact]
    public async Task Resume_AsksTheRequestingClientToChooseASession()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("first"), TextRound("second")));
        await fixture.WaitReadyAsync();
        using var alice = fixture.Client("alice");
        using var bob = fixture.Client("bob");
        using var aliceEvents = await fixture.OpenEventsAsync(alice);
        using var bobEvents = await fixture.OpenEventsAsync(bob);
        await fixture.PostAsync(alice, "/input", new { text = "remember me" });
        await aliceEvents.WaitForAsync("turn.finished");
        await fixture.PostAsync(alice, "/input", new { text = "/clear" });
        await fixture.PostAsync(alice, "/input", new { text = "second session" });
        await aliceEvents.WaitForAsync("turn.finished", value => value.GetProperty("data").GetProperty("reason").GetString() == "completed"
            && aliceEvents.Types().Count(static type => type == "turn.finished") == 2);

        var resume = fixture.PostAsync(alice, "/input", new { text = "/resume" });
        var opened = await aliceEvents.WaitForAsync("interaction.opened", value =>
            value.GetProperty("data").GetProperty("interaction").GetProperty("kind").GetString() == "choose_session");
        var interaction = opened.GetProperty("data").GetProperty("interaction");
        Assert.Equal("alice", interaction.GetProperty("target").GetString());
        var choice = interaction.GetProperty("payload").GetProperty("sessions").EnumerateArray()
            .First(session => session.GetProperty("preview").GetString()!.Contains("remember", StringComparison.Ordinal))
            .GetProperty("id").GetString();
        var stolen = await bob.PostAsync("/interactions/" + interaction.GetProperty("id").GetString(), ServerFixture.Body(new { sessionId = choice }));
        await fixture.PostAsync(alice, "/interactions/" + interaction.GetProperty("id").GetString(), new { sessionId = choice });
        await resume;
        await aliceEvents.WaitForAsync("conversation.replayed");

        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);
        Assert.DoesNotContain(bobEvents.Types(), type => type == "interaction.opened");
        var snapshot = await fixture.GetAsync(bob, "/snapshot");
        Assert.Equal(choice, snapshot.GetProperty("sessionId").GetString());
        Assert.Contains(snapshot.GetProperty("conversation").EnumerateArray(), item => item.GetProperty("kind").GetString() == "message"
            && item.GetProperty("text").GetString() == "remember me");
    }

    [Fact]
    public async Task Children_ListIsEmptyWithoutAgents()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();

        var children = await fixture.GetAsync(fixture.Http, "/children");
        var missing = await fixture.Http.GetAsync("/children/nope");

        Assert.Empty(children.GetProperty("children").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData(false, 1, 0)]
    [InlineData(true, 2, 1)]
    public async Task Children_ChangedAndSnapshotContainCallCountsWhileWaitingForModel(
        bool executeTool, int expectedModelCalls, int expectedToolCalls)
    {
        var task = ToolRound("task-1", "task", """{"agent":"explore","label":"inspect","prompt":"Inspect the workspace"}""");
        var model = executeTool
            ? new ScriptedModel(true, task, ToolRound("list-1", "list", "{}")) { Silent = true }
            : new ScriptedModel(true, task) { Silent = true };
        await using var fixture = await ServerFixture.StartAsync(model, options: static launch => launch with { Agents = "on" });
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "delegate inspection" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);
        var changed = await events.WaitForAsync("child.changed", value =>
        {
            var child = value.GetProperty("data").GetProperty("child");
            return child.GetProperty("status").GetString() == "running"
                && child.GetProperty("modelCalls").GetInt32() == expectedModelCalls
                && child.GetProperty("toolCalls").GetInt32() == expectedToolCalls;
        });
        var snapshot = await fixture.GetAsync(fixture.Http, "/snapshot");

        var liveChild = changed.GetProperty("data").GetProperty("child");
        var snapshotChild = Assert.Single(snapshot.GetProperty("children").EnumerateArray());
        Assert.Equal(liveChild.GetProperty("id").GetString(), snapshotChild.GetProperty("id").GetString());
        Assert.Equal("running", snapshotChild.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, snapshotChild.GetProperty("stopReason").ValueKind);
        Assert.True(snapshot.GetProperty("turnActive").GetBoolean());
        Assert.Equal(expectedModelCalls, snapshotChild.GetProperty("modelCalls").GetInt32());
        Assert.Equal(expectedToolCalls, snapshotChild.GetProperty("toolCalls").GetInt32());
        Assert.True(snapshot.GetProperty("lastSeq").GetInt64() >= changed.GetProperty("seq").GetInt64());
        Assert.DoesNotContain("turn.finished", events.Types());

        await fixture.PostAsync(fixture.Http, "/interrupt", new { });
        await events.WaitForAsync("turn.finished");
    }

    [Fact]
    public async Task Mode_CyclesAndSetsByName()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();

        var first = await fixture.PostAsync(fixture.Http, "/mode", new { action = "set", name = "plan" });
        var bad = await fixture.Http.PostAsync("/mode", ServerFixture.Body(new { action = "set", name = "missing" }));
        var cycled = await fixture.PostAsync(fixture.Http, "/mode", new { action = "cycle" });

        Assert.Equal("plan", first.GetProperty("mode").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("work", cycled.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task ClientRequestId_RunsAnInputOnce()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("once")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi", clientRequestId = "r1" });
        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi", clientRequestId = "r1" });
        await events.WaitForAsync("turn.finished");
        await fixture.PostAsync(fixture.Http, "/input", new { text = "/status" });
        await events.WaitForAsync("report.status");

        Assert.Single(events.Types(), type => type == "message.sent");
    }

    [Fact]
    public async Task Shutdown_ClosesTheSessionAndRemovesTheDiscoveryFile()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false, TextRound("saved")));
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var listening = JsonDocument.Parse(fixture.Output.Trim()).RootElement;
        var discovery = listening.GetProperty("discovery").GetString()!;
        Assert.True(File.Exists(discovery));
        Assert.DoesNotContain(ServerFixture.Token, File.ReadAllText(discovery), StringComparison.Ordinal);
        Assert.DoesNotContain(ServerFixture.Token, fixture.Output, StringComparison.Ordinal);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "hi" });
        await events.WaitForAsync("turn.finished");

        await fixture.PostAsync(fixture.Http, "/shutdown", new { });
        var closing = await events.WaitForAsync("server.closing");

        Assert.Equal(0, await fixture.ExitAsync());
        Assert.True(closing.GetProperty("data").GetProperty("saved").GetBoolean());
        Assert.Equal("request", closing.GetProperty("data").GetProperty("reason").GetString());
        var stopped = StoppedLine(fixture);
        Assert.Equal(0, stopped.GetProperty("exitCode").GetInt32());
        Assert.Equal("request", stopped.GetProperty("reason").GetString());
        Assert.True(stopped.GetProperty("saved").GetBoolean());
        Assert.Equal(closing.GetProperty("data").GetProperty("sessionId").GetString(), stopped.GetProperty("sessionId").GetString());
        await fixture.Server.DisposeAsync();
        Assert.False(File.Exists(discovery));
    }

    [Fact]
    public async Task Interrupt_AnnouncesClosingWithTheReason()
    {
        var model = new ScriptedModel(true);
        await using var fixture = await ServerFixture.StartAsync(model);
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await fixture.PostAsync(fixture.Http, "/input", new { text = "long task" });
        await model.Held.Task.WaitAsync(ServerFixture.Wait);

        fixture.Server.Shutdown(Hosting.ServerStopReason.Interrupt);
        var state = await events.WaitForAsync("server.state", value =>
            value.GetProperty("data").GetProperty("state").GetString() == "closing");
        var closing = await events.WaitForAsync("server.closing");

        Assert.Equal(0, await fixture.ExitAsync());
        Assert.Equal("interrupt", state.GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal("interrupt", closing.GetProperty("data").GetProperty("reason").GetString());
        Assert.Contains("turn.finished", events.Types());
        Assert.Contains("Stopping  Ctrl+C", fixture.Error, StringComparison.Ordinal);
        Assert.Contains("Session saved", fixture.Error, StringComparison.Ordinal);
        Assert.Contains("Server stopped", fixture.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Interrupt_WhileAwaitingTrustStopsWithoutFailing()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false), trusted: false);
        using var events = await fixture.OpenEventsAsync(fixture.Http);
        await events.WaitForAsync("interaction.opened");

        fixture.Server.Shutdown(Hosting.ServerStopReason.Interrupt);

        Assert.Equal(0, await fixture.ExitAsync());
        Assert.Equal("interrupt", StoppedLine(fixture).GetProperty("reason").GetString());
        Assert.False(StoppedLine(fixture).GetProperty("saved").GetBoolean());
        await events.WaitForAsync("interaction.cancelled");
        var state = await events.WaitForAsync("server.state", value =>
            value.GetProperty("data").GetProperty("state").GetString() == "closing");
        Assert.Equal("interrupt", state.GetProperty("data").GetProperty("reason").GetString());
        Assert.DoesNotContain("failed", events.Types().Where(static type => type == "server.state"));
        Assert.Contains("Waiting for a client to answer a startup question", fixture.Error, StringComparison.Ordinal);
        Assert.Contains("Server stopped", fixture.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_SummaryListsTheAddressAfterTheListeningLine()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();
        var url = new Uri(JsonDocument.Parse(fixture.Output.Trim()).RootElement.GetProperty("url").GetString()!);

        var lines = fixture.Error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains(lines, line => line == "Server     " + url.ToString().TrimEnd('/'));
        Assert.Contains(lines, line => line == "Listen     127.0.0.1");
        Assert.Contains(lines, line => line == "Port       " + url.Port);
        Assert.Contains(lines, line => line.StartsWith("Workspace  ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line == "Auth       token");
        Assert.Contains(lines, line => line == "Token      supplied at launch");
        Assert.Contains("Ctrl+C stops the server.", lines);
        Assert.DoesNotContain(ServerFixture.Token, fixture.Error, StringComparison.Ordinal);
        Assert.Single(fixture.Output.Trim().Split('\n'));
    }

    [Fact]
    public async Task QuitCommand_EndsTheProcess()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();

        using var events = await fixture.OpenEventsAsync(fixture.Http);
        var quit = await fixture.PostAsync(fixture.Http, "/input", new { text = "/quit" });
        var closing = await events.WaitForAsync("server.closing");

        Assert.True(quit.GetProperty("quit").GetBoolean());
        Assert.Equal(0, await fixture.ExitAsync());
        Assert.Equal("quit", closing.GetProperty("data").GetProperty("reason").GetString());
    }

    /// <summary>stdout is the listening line, then the stopped line.</summary>
    private static JsonElement StoppedLine(ServerFixture fixture)
    {
        var lines = fixture.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("listening", JsonDocument.Parse(lines[0]).RootElement.GetProperty("event").GetString());
        var stopped = JsonDocument.Parse(lines[1]).RootElement.Clone();
        Assert.Equal("stopped", stopped.GetProperty("event").GetString());
        return stopped;
    }

    private static ChatStreamEvent[] TextRound(string text) =>
    [
        new ChatTextDelta(0, 0, ChatRole.Assistant, text),
        new ChatCandidateCompleted(0, FinishReason.Stop)
    ];

    private static ChatStreamEvent[] ToolRound(string callId, string name, string arguments) =>
    [
        new ChatToolCallDelta(0, 0, callId, name, arguments, ToolInputKind.Json),
        new ChatCandidateCompleted(0, FinishReason.ToolCalls)
    ];
    private static object Attachment(string kind, int number) => new { type = "attachment", kind, number };

    private static object[] Parts(string text, string kind, int number) =>
        [new { type = "text", text }, Attachment(kind, number)];

}
