using System.Text.Json;
using System.Text.Json.Nodes;

using Crystal.Tools;

using CrystalCode.Bridge.Tests.Support;
using CrystalCode.Bridge.Wire;
using CrystalCode.Engine.Approvals;

using Xunit;

namespace CrystalCode.Bridge.Tests;

/// <summary>Tool call updates and permission requests over the wire.</summary>
public sealed class BridgeToolTests
{
    [Fact]
    public async Task Permission_AllowOnce_RunsTheToolAndCompletesTheCall()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "bash", """{"command":"echo bridged"}"""),
            ScriptedModel.TextRound("done"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        fixture.OnRequest = static (method, _) => method == "session/request_permission" ? BridgeProtocolTests.Selected("once") : null;
        var id = await fixture.OpenAsync();

        var response = await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "run it" } } });

        Assert.Equal("end_turn", response.GetProperty("result").GetProperty("stopReason").GetString());
        var request = await fixture.WaitForAsync(static message => Method(message) == "session/request_permission");
        var parameters = request.GetProperty("params");
        Assert.Equal(id, parameters.GetProperty("sessionId").GetString());
        var call = parameters.GetProperty("toolCall");
        Assert.Equal("call-1", call.GetProperty("toolCallId").GetString());
        Assert.Equal("execute", call.GetProperty("kind").GetString());
        Assert.Equal("Bash  echo bridged", call.GetProperty("title").GetString());
        Assert.Equal("echo bridged", call.GetProperty("rawInput").GetProperty("command").GetString());
        var options = parameters.GetProperty("options").EnumerateArray()
            .Select(static option => option.GetProperty("optionId").GetString())
            .ToArray();
        Assert.Equal("once", options[0]);
        Assert.Equal("deny", options[^1]);

        var updates = fixture.Updates().Where(static update => ToolCallId(update) == "call-1").ToArray();
        Assert.Equal("tool_call", updates[0].GetProperty("sessionUpdate").GetString());
        Assert.Equal(1, updates.Count(static update => update.GetProperty("sessionUpdate").GetString() == "tool_call"));
        var final = updates[^1];
        Assert.Equal("completed", final.GetProperty("status").GetString());
        Assert.Contains("bridged", final.GetProperty("content")[0].GetProperty("content").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Permission_Deny_FailsTheCallWithTheRejection()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "bash", """{"command":"echo never"}"""),
            ScriptedModel.TextRound("ok"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        fixture.OnRequest = static (method, _) => method == "session/request_permission" ? BridgeProtocolTests.Selected("deny") : null;
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "run it" } } });

        var final = fixture.Updates().Last(static update => ToolCallId(update) == "call-1");
        Assert.Equal("failed", final.GetProperty("status").GetString());
        Assert.DoesNotContain("never\n", final.GetProperty("content")[0].GetProperty("content").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("direct", false)]
    [InlineData("direct", true)]
    [InlineData("primary", true)]
    [InlineData("extended", true)]
    [InlineData("failed", true)]
    public async Task Permission_SelectedDeny_PassesReasonToTheModelOnlyWithOptIn(string prompt, bool optedIn)
    {
        const string allow = """{"outcome":"allow","risk_level":"low","user_authorization":"high","rationale":"Requested."}""";
        const string ask = """{"outcome":"ask","risk_level":"medium","user_authorization":"low","rationale":"Needs input."}""";
        const string reason = "Keep App.cs unchanged.";
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "write", """{"path":"App.cs","contents":"unexpected"}"""),
            ScriptedModel.TextRound("done"))
        {
            CompletionTexts = prompt switch
            {
                "primary" => [ask],
                "extended" => [allow, ask],
                "failed" => ["Unusable reviewer response."],
                _ => []
            }
        };
        await using var fixture = await BridgeFixture.StartAsync(model, options: options => options with
        {
            Approval = prompt == "direct" ? "default" : "audit",
            Topic = "off",
            ExtendedApprovalProvider = prompt == "extended" ? options.Provider : null,
            ExtendedApprovalModelId = prompt == "extended" ? options.Model : null
        });
        fixture.OnRequest = static (method, _) => method == "session/request_permission"
            ? new JsonObject
            {
                ["outcome"] = new JsonObject { ["outcome"] = "selected", ["optionId"] = "deny" },
                ["_meta"] = new JsonObject { ["crystal"] = new JsonObject { ["denialReason"] = "  " + reason + "  " } }
            }
            : null;
        var id = await fixture.OpenAsync(
            optedIn ? new { _meta = new { crystal = new { permissionDenialReason = new { } } } } : null);

        var response = await fixture.RequestAsync("session/prompt", new
        {
            sessionId = id,
            prompt = new[] { new { type = "text", text = "Propose a change to App.cs." } }
        });

        Assert.Equal("end_turn", response.GetProperty("result").GetProperty("stopReason").GetString());
        var request = await fixture.WaitForAsync(static message => Method(message) == "session/request_permission");
        if (prompt != "direct")
        {
            var crystal = request.GetProperty("params").GetProperty("_meta").GetProperty("crystal");
            var verdict = crystal.GetProperty(prompt == "extended" ? "extendedReview" : "review");
            Assert.Equal("ask", verdict.GetProperty("outcome").GetString());
            if (prompt == "failed")
            {
                Assert.Contains("did not return a usable assessment", verdict.GetProperty("rationale").GetString(), StringComparison.Ordinal);
            }
        }

        var result = Assert.Single(model.Requests[^1].Items.OfType<ToolResult>());
        const string rejection = "The user declined this action. Do not retry the same call. Change the approach or ask the user.";
        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Equal(optedIn ? rejection + "\nReason from the user: " + reason : rejection, result.Text);
        Assert.False(File.Exists(Path.Combine(fixture.Workspace, "App.cs")));
    }

    [Theory]
    [InlineData("""{"outcome":"selected","optionId":"deny"}""", "null", false)]
    [InlineData("""{"outcome":"selected","optionId":"deny"}""", "42", false)]
    [InlineData("""{"outcome":"selected","optionId":"deny"}""", "\" \\t \"", false)]
    [InlineData("""{"outcome":"selected","optionId":"deny"}""", "\"\\uD800\"", false)]
    [InlineData("""{"outcome":"selected","optionId":"maybe"}""", "\"A reason\"", false)]
    [InlineData("""{"outcome":"cancelled"}""", "\"A reason\"", false)]
    [InlineData("""{"outcome":"selected","optionId":"once"}""", "\"A reason\"", true)]
    public void PermissionChoice_IgnoresInapplicableReasons(string outcome, string reason, bool allows)
    {
        using var result = JsonDocument.Parse(
            $$"""{"outcome":{{outcome}},"_meta":{"crystal":{"denialReason":{{reason}} } } }""");

        var choice = PermissionWire.Choice(result.RootElement, reusable: false, acceptsDenialReason: true);

        Assert.Same(allows ? ApprovalChoice.AllowOnce : ApprovalChoice.Deny, choice);
    }

    [Fact]
    public async Task Permission_UnofferedOrCancelledOutcome_IsDeny()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "bash", """{"command":"echo one"}"""),
            ScriptedModel.ToolRound("call-2", "bash", """{"command":"echo two"}"""),
            ScriptedModel.TextRound("ok"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        var answers = new Queue<JsonElement>(
        [
            JsonDocument.Parse("""{"outcome":{"outcome":"selected","optionId":"maybe"}}""").RootElement,
            JsonDocument.Parse("""{"outcome":{"outcome":"cancelled"}}""").RootElement
        ]);
        fixture.OnRequest = (method, _) => method == "session/request_permission"
            ? System.Text.Json.Nodes.JsonNode.Parse(answers.Dequeue().GetRawText())
            : null;
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "run" } } });

        Assert.Equal("failed", fixture.Updates().Last(static update => ToolCallId(update) == "call-1").GetProperty("status").GetString());
        Assert.Equal("failed", fixture.Updates().Last(static update => ToolCallId(update) == "call-2").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_DuringAPendingPermission_CancelsTheRequestAndTheTurn()
    {
        var model = new ScriptedModel(false, ScriptedModel.ToolRound("call-1", "bash", """{"command":"echo wait"}"""));
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync();

        var (_, response) = await fixture.StartRequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "run" } } });
        var request = await fixture.WaitForAsync(static message => Method(message) == "session/request_permission");
        await fixture.NotifyAsync("session/cancel", new { sessionId = id });

        Assert.Equal("cancelled", (await response.WaitAsync(BridgeFixture.Wait)).GetProperty("result").GetProperty("stopReason").GetString());
        var cancelled = await fixture.WaitForAsync(static message => Method(message) == "$/cancel_request");
        Assert.Equal(request.GetProperty("id").GetInt64(), cancelled.GetProperty("params").GetProperty("requestId").GetInt64());
    }

    [Fact]
    public async Task Edit_SendsADiffComputedFromDisk()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "edit", """{"path":"notes.txt","old_string":"alpha","new_string":"beta"}"""),
            ScriptedModel.TextRound("edited"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Approval = "edit" });
        File.WriteAllText(Path.Combine(fixture.Workspace, "notes.txt"), "alpha\n");
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "edit" } } });

        var first = fixture.Updates().First(static update => ToolCallId(update) == "call-1");
        Assert.Equal("tool_call", first.GetProperty("sessionUpdate").GetString());
        Assert.Equal("edit", first.GetProperty("kind").GetString());
        var announced = fixture.Updates().First(static update => ToolCallId(update) == "call-1"
            && update.GetProperty("_meta").GetProperty("crystal").GetProperty("event").GetString() == "ToolCallsIssued");
        Assert.Equal("Edit  notes.txt", announced.GetProperty("title").GetString());
        var path = Path.Combine(fixture.Workspace, "notes.txt");
        // The engine resolves the workspace root, so /var may read /private/var.
        var location = announced.GetProperty("locations")[0].GetProperty("path").GetString()!;
        Assert.True(Path.IsPathFullyQualified(location));
        Assert.EndsWith(Path.Combine("workspace", "notes.txt"), location, StringComparison.Ordinal);
        var diff = announced.GetProperty("content")[0];
        Assert.Equal("diff", diff.GetProperty("type").GetString());
        Assert.Equal("alpha\n", diff.GetProperty("oldText").GetString());
        Assert.Equal("beta\n", diff.GetProperty("newText").GetString());
        var passed = fixture.Updates().First(static update => ToolCallId(update) == "call-1"
            && update.GetProperty("_meta").GetProperty("crystal").GetProperty("event").GetString() == "ApprovalPassed");
        Assert.Equal("in_progress", passed.GetProperty("status").GetString());
        Assert.Equal("beta\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task MultiEdit_SendsDiffsAndLocationsForEachFile()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "multi_edit",
                """
                {"files":[
                  {"path":"first.txt","edits":[{"old_string":"alpha","new_string":"beta"}]},
                  {"path":"second.txt","edits":[{"old_string":"alpha","new_string":"gamma"}]}
                ]}
                """),
            ScriptedModel.TextRound("edited"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Approval = "edit" });
        var first = Path.Combine(fixture.Workspace, "first.txt");
        var second = Path.Combine(fixture.Workspace, "second.txt");
        File.WriteAllText(first, "alpha");
        File.WriteAllText(second, "alpha");
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "edit" } } });

        var announced = fixture.Updates().First(static update => ToolCallId(update) == "call-1"
            && update.GetProperty("_meta").GetProperty("crystal").GetProperty("event").GetString() == "ToolCallsIssued");
        Assert.Equal("edit", announced.GetProperty("kind").GetString());
        Assert.Equal(2, announced.GetProperty("locations").GetArrayLength());
        Assert.Collection(announced.GetProperty("content").EnumerateArray(),
            diff => Assert.Equal("beta", diff.GetProperty("newText").GetString()),
            diff => Assert.Equal("gamma", diff.GetProperty("newText").GetString()));
        Assert.Equal("beta", File.ReadAllText(first));
        Assert.Equal("gamma", File.ReadAllText(second));
    }

    [Fact]
    public async Task MultiEdit_ContinueOnError_PreviewsEligibleFilesAndReportsPartialResult()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "multi_edit",
                """
                {"continue_on_error":true,"files":[
                  {"path":"missing.txt","edits":[{"old_string":"alpha","new_string":"beta"}]},
                  {"path":"notes.txt","edits":[{"old_string":"alpha","new_string":"gamma"}]}
                ]}
                """),
            ScriptedModel.TextRound("edited"));
        await using var fixture = await BridgeFixture.StartAsync(model, options: static launch => launch with { Approval = "edit" });
        var path = Path.Combine(fixture.Workspace, "notes.txt");
        File.WriteAllText(path, "alpha");
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "edit" } } });

        var updates = fixture.Updates().Where(static update => ToolCallId(update) == "call-1").ToArray();
        var announced = updates.First(static update => update.GetProperty("_meta").GetProperty("crystal")
            .GetProperty("event").GetString() == "ToolCallsIssued");
        Assert.Equal(2, announced.GetProperty("locations").GetArrayLength());
        var diff = Assert.Single(announced.GetProperty("content").EnumerateArray());
        Assert.Equal("notes.txt", Path.GetFileName(diff.GetProperty("path").GetString()));
        Assert.Equal("gamma", diff.GetProperty("newText").GetString());

        var modelResult = Assert.Single(model.Requests[^1].Items.OfType<ToolResult>());
        Assert.Equal(ToolResultStatus.Failure, modelResult.Status);
        Assert.Contains("missing.txt: File not found", modelResult.Text, StringComparison.Ordinal);
        Assert.Contains("Edited notes.txt. Replacements: 1.", modelResult.Text, StringComparison.Ordinal);
        Assert.Equal("failed", updates[^1].GetProperty("status").GetString());
        Assert.Equal(modelResult.Text, updates[^1].GetProperty("rawOutput").GetProperty("text").GetString());
        Assert.Equal("gamma", File.ReadAllText(path));
    }

    [Fact]
    public async Task Todos_BecomeAPlan()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "todowrite", """{"todos":[{"id":"a","content":"First","status":"in_progress"},{"id":"b","content":"Second","status":"cancelled"}]}"""),
            ScriptedModel.TextRound("planned"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync();

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "plan" } } });

        var plan = fixture.Updates().Last(static update => update.GetProperty("sessionUpdate").GetString() == "plan");
        var entries = plan.GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());
        Assert.Equal("in_progress", entries[0].GetProperty("status").GetString());
        Assert.Equal("completed", entries[1].GetProperty("status").GetString());
        Assert.Equal("cancelled", entries[1].GetProperty("_meta").GetProperty("crystal").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Todos_WithPlanCapability_ReplaceAndRemoveTheSamePlan()
    {
        var model = new ScriptedModel(false,
            ScriptedModel.ToolRound("call-1", "todowrite", """{"todos":[{"id":"a","content":"First","status":"in_progress"}]}"""),
            ScriptedModel.ToolRound("call-2", "todowrite", """{"todos":[{"id":"a","content":"First","status":"completed"},{"id":"b","content":"Second","status":"in_progress"}]}"""),
            ScriptedModel.ToolRound("call-3", "todowrite", """{"todos":[]}"""),
            ScriptedModel.TextRound("finished"));
        await using var fixture = await BridgeFixture.StartAsync(model);
        var id = await fixture.OpenAsync(new { plan = new { } });

        await fixture.RequestAsync("session/prompt", new { sessionId = id, prompt = new[] { new { type = "text", text = "plan" } } });

        var updates = fixture.Updates();
        Assert.DoesNotContain(updates, static update => update.GetProperty("sessionUpdate").GetString() == "plan");
        var plans = updates.Where(static update => update.GetProperty("sessionUpdate").GetString() == "plan_update")
            .Select(static update => update.GetProperty("plan")).ToArray();
        var planId = plans[0].GetProperty("planId").GetString();
        Assert.All(plans, plan =>
        {
            Assert.Equal("items", plan.GetProperty("type").GetString());
            Assert.Equal(planId, plan.GetProperty("planId").GetString());
        });
        Assert.Single(plans[0].GetProperty("entries").EnumerateArray());
        var entries = plans[^1].GetProperty("entries");
        Assert.Equal(2, entries.GetArrayLength());
        Assert.Equal("completed", entries[0].GetProperty("status").GetString());
        var removed = Assert.Single(updates, static update => update.GetProperty("sessionUpdate").GetString() == "plan_removed");
        Assert.Equal(planId, removed.GetProperty("planId").GetString());
    }

    private static string? Method(JsonElement message) =>
        message.TryGetProperty("method", out var method) ? method.GetString() : null;

    private static string? ToolCallId(JsonElement update) =>
        update.TryGetProperty("toolCallId", out var id) ? id.GetString() : null;
}
