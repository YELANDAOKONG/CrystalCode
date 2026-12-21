using System.Reflection;
using System.Text.Json;

using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Endpoints;
using CrystalCode.Server.Hosting;
using CrystalCode.Server.Interactions;
using CrystalCode.Server.Security;
using CrystalCode.Server.Tests.Support;
using CrystalCode.Server.Wire;

using Xunit;

namespace CrystalCode.Server.Tests;

/// <summary>
/// The server must not lose an engine capability. These guards fail when
/// the engine or Crystal grows a public operation, an event, a stream event,
/// or a slash verb that the server does not map.
/// </summary>
public sealed class ServerParityTests
{
    [Fact]
    public void ModelsReport_IdentifiesCurrentProviderForSharedNames()
    {
        var current = new ModelSelection(new ProviderName("a"), "shared");
        var report = new ModelsReported([current, new(new ProviderName("b"), "shared")], current, "fallback");
        Assert.Equal("report.models", WireEvents.Type(report));
        Assert.True(WireEvents.IsReply(report));
        using var document = JsonDocument.Parse(Json.Write(writer => WireEvents.Data(writer, report)));
        var models = document.RootElement.GetProperty("data").GetProperty("models");
        Assert.True(models[0].GetProperty("current").GetBoolean());
        Assert.False(models[1].GetProperty("current").GetBoolean());
        Assert.Equal("b", models[1].GetProperty("provider").GetString());
        Assert.Equal("shared", models[1].GetProperty("model").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AccessReports_CarryRulesDirectly(bool defaults)
    {
        var listing = new AccessListing(defaults ? null : new("/work", "write"), [new("/docs", "read", "/alias")]);
        var report = new AccessReported(listing);
        Assert.Equal("report.access", WireEvents.Type(report));
        Assert.True(WireEvents.IsReply(report));
        using var document = JsonDocument.Parse(Json.Write(writer => WireEvents.Data(writer, report)));
        var access = document.RootElement.GetProperty("data");
        Assert.False(access.TryGetProperty("text", out _));
        Assert.Equal(defaults ? "default" : "session", access.GetProperty("scope").GetString());
        Assert.Equal(!defaults, access.TryGetProperty("workspace", out _));
        var rule = Assert.Single(access.GetProperty("rules").EnumerateArray());
        Assert.Equal("/docs", rule.GetProperty("path").GetString());
        Assert.Equal("read", rule.GetProperty("mode").GetString());
        Assert.False(rule.TryGetProperty("sourcePath", out _));
    }

    [Fact]
    public void TurnFailure_WireCarriesStructuredProviderFacts()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            WireEvents.Data(writer, new ErrorWritten("The provider denied access.")
            {
                TurnFailure = true,
                Failure = new TurnFailureDetails(
                    "The provider denied access.",
                    401,
                    "invalid_api_key",
                    "OpenAI request failed (HTTP 401). Invalid API key",
                    "Invalid API key")
            });
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(stream.ToArray());
        var failure = document.RootElement.GetProperty("data").GetProperty("failure");
        Assert.Equal(401, failure.GetProperty("httpStatusCode").GetInt32());
        Assert.Equal("invalid_api_key", failure.GetProperty("errorCode").GetString());
        Assert.Equal("OpenAI request failed (HTTP 401). Invalid API key", failure.GetProperty("message").GetString());
        Assert.Equal("Invalid API key", failure.GetProperty("providerMessage").GetString());
    }

    /// <summary>
    /// Each public <see cref="CodingSession"/> member a front end may call, and
    /// the route or mechanism that reaches it. An entry without a route names
    /// why the server does not expose it.
    /// </summary>
    private static readonly Dictionary<string, string> SessionMembers = new(StringComparer.Ordinal)
    {
        ["Create"] = "SessionLaunch.CreateSession at startup",
        ["StartAsync"] = "ServerSession.RunAsync",
        ["SubmitAsync"] = "POST /input",
        ["SubmitQuickPromptAsync"] = "POST /quick-prompts/{name}/send",
        ["CompleteTurnAsync"] = "SessionRunner",
        ["FinishTurnAsync"] = "SessionRunner shutdown",
        ["TryInterrupt"] = "POST /interrupt",
        ["TryTransferDraftAttachments"] = "Server submit and retract use the same client origin",
        ["TryRecall"] = "POST /recall",
        ["TryRetractQueuedContent"] = "Used by the existing queue retraction operation",
        ["TryRetractQueued"] = "POST /queue/retract",
        ["RecallPending"] = "Recall state is part of POST /recall and message.recalled",
        ["TogglePlan"] = "POST /mode toggle-plan",
        ["CycleMode"] = "POST /mode cycle",
        ["TrySetMode"] = "POST /mode set",
        ["TrySetTitle"] = "The shared /title command is available through POST /input",
        ["PendingSettings"] = "chrome.pending, the snapshot, and POST /mode",
        ["ListStatusLineFields"] = "/statusline lists built-in and loaded plugin fields",
        ["SetStatusLine"] = "/statusline on, off, reset or ordered fields. Title case is a terminal display preference.",
        ["SetVerbose"] = "POST /verbose",
        ["NotifyDraftChanged"] = "PUT /draft",
        ["CloseAsync"] = "ServerSession shutdown",
        ["Close"] = "CloseAsync covers it",
        ["TrySetDirectoryAccess"] = "/access through POST /input",
        ["TryAttachResource"] = "POST /resources/{kind}",
        ["GetMaximumAttachmentBytes"] = "POST /resources/{kind} validates the upload size before reading",
        ["TryAttachResourceFile"] = "Terminal and Bridge clipboard file paths",
        ["SubmitDraftAsync"] = "Terminal prompt capture; this surface uses SessionRunner",
        ["TryHandleAttachmentCommand"] = "Terminal /attach command",
        ["PasteClipboardAttachmentsAsync"] = "Terminal clipboard",
        ["TryAttachImage"] = "Used by TryAttachResource for POST /resources/image",
        ["TryAttachImageFile"] = "Terminal and Bridge local file intake; Server uploads bytes",
        ["TryGetImage"] = "Image-specific API; Server uses GetAttachment",
        ["GetAttachmentForCurrentOrigin"] = "GET /resources/{kind}/{number} for committed media and owned previews",
        ["GetAttachment"] = "GET /resources/{kind}/{number}",
        ["TryExport"] = "GET /export",
        ["TryCancelSideQuestion"] = "POST /side/cancel",
        ["ClearSideQuestions"] = "POST /side/clear",
        ["Enqueue"] = "SessionRunner uses EnqueueAsync",
        ["EnqueueAsync"] = "SessionRunner",
        ["BeginOrigin"] = "SessionRunner per request",
        ["CurrentOrigin"] = "InteractionBroker",
        ["AgentsEnabled"] = "chrome.agentsEnabled",
        ["TurnActive"] = "snapshot.turnActive",
        ["TurnTask"] = "SessionRunner",
        ["PlanMode"] = "chrome.planMode",
        ["CustomMode"] = "chrome.mode",
        ["SessionId"] = "envelope sessionId",
        ["MoveSession"] = "PUT /sessions/{id}/category",
        ["ListSavedSessions"] = "GET /sessions",
        ["GetStats"] = "GET /stats",
        ["ListEstimators"] = "GET /estimators",
        ["GetEstimator"] = "GET /estimator",
        ["SetEstimator"] = "PUT /estimator",
        ["EstimateTokens"] = "POST /estimator/estimate",
        ["GetEstimatorStatistics"] = "GET /estimator/statistics",
        ["ResetEstimatorStatistics"] = "DELETE /estimator/statistics",
        ["ListModels"] = "GET /models",
        ["ListOptions"] = "GET /options",
        ["ListAgents"] = "GET /agents",
        ["ListSkills"] = "GET /skills",
        ["ListMcp"] = "GET /mcp",
        ["ListPlugins"] = "GET /plugins",
        ["ListBashPreviews"] = "GET /bash/previews",
        ["ListBackgroundTasks"] = "GET /tasks",
        ["GetPursue"] = "GET /pursue",
        ["GetPursueConfiguration"] = "GET /pursue/configuration",
        ["ListPursueChecks"] = "GET /pursue/checks",
        ["GetPursueCheck"] = "GET /pursue/checks/{id}",
        ["TryReadBackgroundTaskLog"] = "GET /tasks/{id}/logs"
    };

    [Fact]
    public void EveryPublicSessionMember_IsMapped()
    {
        var members = typeof(CodingSession)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static member => member is MethodInfo { IsSpecialName: false } or PropertyInfo)
            .Select(static member => member.Name)
            .Where(static name => name is not ("Equals" or "GetHashCode" or "ToString" or "GetType"))
            .Distinct()
            .ToArray();

        var unmapped = members.Where(name => !SessionMembers.ContainsKey(name)).ToArray();
        Assert.True(unmapped.Length == 0, "Unmapped CodingSession members: " + string.Join(", ", unmapped));
    }

    [Fact]
    public void EveryFrontEndContract_IsImplemented()
    {
        var properties = typeof(SessionFrontEnd).GetProperties().Select(static property => property.PropertyType).ToArray();
        var broker = typeof(InteractionBroker);

        Assert.All(
            properties.Where(static type => type.IsInterface && !type.IsGenericType && type != typeof(ISessionObserver)),
            contract => Assert.True(contract.IsAssignableFrom(broker), contract.Name));
        Assert.Contains(typeof(ISessionObserver), properties);
        Assert.True(typeof(ISessionObserver).IsAssignableFrom(typeof(Events.EventHub)));
        Assert.NotNull(broker.GetMethod(nameof(InteractionBroker.ChooseChildAsync)));
    }

    [Fact]
    public void EverySessionEvent_HasAWireType()
    {
        var events = typeof(SessionEvent).Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(SessionEvent)) && !type.IsAbstract);

        var unmapped = events.Where(static type => !WireEvents.SessionTypes.ContainsKey(type)).Select(static type => type.Name).ToArray();
        Assert.True(unmapped.Length == 0, "Unmapped session events: " + string.Join(", ", unmapped));
    }

    [Fact]
    public void EveryStreamEvent_HasAWireType()
    {
        var events = typeof(ChatStreamEvent).Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(ChatStreamEvent)) && !type.IsAbstract);

        var unmapped = events.Where(static type => !WireEvents.StreamTypes.ContainsKey(type)).Select(static type => type.Name).ToArray();
        Assert.True(unmapped.Length == 0, "Unmapped stream events: " + string.Join(", ", unmapped));
    }

    /// <summary>
    /// Front ends probe these <c>GET /info</c> fields instead of a version.
    /// Renaming or removing one silently breaks them, so the names are fixed
    /// here and listed in docs/server.md. Adding a field is allowed.
    /// </summary>
    [Fact]
    public async Task Info_KeepsTheFieldNamesFrontEndsProbe()
    {
        await using var fixture = await ServerFixture.StartAsync(new ScriptedModel(false));
        await fixture.WaitReadyAsync();

        var info = await fixture.GetAsync(fixture.Http, "/info");

        string[] contract =
        [
            "product", "build", "state", "startedUtc", "scope", "authentication",
            "operations", "sessionCategories", "eventTypes", "interactionKinds", "slashCommands"
        ];
        foreach (var name in contract)
        {
            Assert.True(info.TryGetProperty(name, out _), "GET /info lost the field " + name);
        }

        foreach (var name in new[] { "operations", "sessionCategories", "eventTypes", "interactionKinds", "slashCommands" })
        {
            Assert.Equal(System.Text.Json.JsonValueKind.Array, info.GetProperty(name).ValueKind);
        }
    }

    [Fact]
    public void Info_ListsEveryRoute()
    {
        Assert.Equal(52, ServerEndpoints.Operations.Count);
        Assert.Contains("GET /stats", ServerEndpoints.Operations);
        Assert.Contains("GET /bash/previews", ServerEndpoints.Operations);
        Assert.Contains("POST /estimator/estimate", ServerEndpoints.Operations);
        Assert.Contains("DELETE /estimator/statistics", ServerEndpoints.Operations);
        Assert.Contains("GET /session/stats", ServerEndpoints.Operations);
        Assert.Contains("session.stats.changed", ServerEndpoints.ServerEventTypes);
        Assert.Contains("PUT /sessions/{id}/category", ServerEndpoints.Operations);
        Assert.Contains("POST /recall", ServerEndpoints.Operations);
        Assert.Contains("POST /queue/retract", ServerEndpoints.Operations);
        Assert.Contains("GET /pursue/checks/{id}", ServerEndpoints.Operations);
    }

    [Fact]
    public async Task LiteralApiKey_NeverReachesTheWire()
    {
        const string secret = "sk-literal-secret-should-never-leak-1234";
        await using var fixture = await ServerFixture.StartAsync(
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
        await fixture.WaitReadyAsync();
        using var events = await fixture.OpenEventsAsync(fixture.Http);

        foreach (var command in new[] { "/tools", "/status full", "/stats", "/help", "/model", "/todos" })
        {
            await fixture.PostAsync(fixture.Http, "/input", new { text = command });
        }

        await events.WaitForAsync("report.help");
        await events.WaitForAsync("report.models");
        var snapshot = await fixture.Http.GetStringAsync("/snapshot");
        var info = await fixture.Http.GetStringAsync("/info");
        foreach (var route in new[] { "/models", "/options", "/agents", "/skills", "/mcp", "/plugins", "/sessions", "/tasks" })
        {
            Assert.DoesNotContain(secret, await fixture.Http.GetStringAsync(route), StringComparison.Ordinal);
        }

        lock (events.Seen)
        {
            Assert.All(events.Seen, value => Assert.DoesNotContain(secret, value.GetRawText(), StringComparison.Ordinal));
        }

        Assert.DoesNotContain(secret, snapshot, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, info, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_DoesNotReferenceTheTerminal()
    {
        var referenced = typeof(CrystalServer).Assembly.GetReferencedAssemblies()
            .Select(static name => name.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("CrystalCode.Engine", referenced);
        Assert.DoesNotContain("CrystalCode.Display", referenced);
        Assert.DoesNotContain("CrystalCode", referenced);
        Assert.DoesNotContain("Spectre.Console", referenced);
        Assert.DoesNotContain("Terminal.Gui", referenced);
        Assert.DoesNotContain("System.Console", referenced);
    }

    [Fact]
    public void WireJson_UsesNoVersionIdentifier()
    {
        Assert.All(ServerEndpoints.Operations, route => Assert.DoesNotMatch(@"/v\d", route));
        Assert.All(WireEvents.SessionTypes.Values, type => Assert.DoesNotMatch(@"v\d", type));
        var envelope = Json.Write(writer => WireEvents.Data(writer, new TurnStarted()));
        Assert.DoesNotContain("version", envelope, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OpaqueReasoningState_IsNotSent()
    {
        var state = new Crystal.Reasoning.OpaqueReasoningState("vendor.format", "opaque-bytes"u8.ToArray());
        var text = Json.Write(writer => WireEvents.Data(writer,
            new StreamReceived(new ChatReasoningStateReceived(0, 0, state))));

        Assert.Contains("vendor.format", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String("opaque-bytes"u8.ToArray()), text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(text);
        Assert.False(document.RootElement.GetProperty("data").TryGetProperty("data", out _));
    }

    [Fact]
    public void MessageSent_WritesOrderedTextAndAttachmentParts()
    {
        var content = new SessionContent([new SessionTextPart("look "), new SessionAttachmentPart(ResourceKind.Image, 3)]);
        var text = Json.Write(writer => WireEvents.Data(writer, new UserMessageSent(content.Text) { Content = content }));
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement.GetProperty("data");

        Assert.Equal("look ", data.GetProperty("text").GetString());
        var reference = data.GetProperty("content")[1];
        Assert.Equal("image", reference.GetProperty("kind").GetString());
        Assert.Equal(3, reference.GetProperty("number").GetInt32());
    }

    [Fact]
    public void LoadingProgressed_WritesKindAndName()
    {
        var text = Json.Write(writer => WireEvents.Data(writer, new LoadingProgressed(LoadingKind.McpServer, "docs")));
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement.GetProperty("data");

        Assert.Equal("loading.progressed", WireEvents.Type(new LoadingProgressed(LoadingKind.Plugin, "p")));
        Assert.Equal("mcp_server", data.GetProperty("kind").GetString());
        Assert.Equal("docs", data.GetProperty("name").GetString());
    }

    [Fact]
    public void CacheUsageChanged_WritesCacheTotals()
    {
        var usage = new SessionCacheUsage
        {
            RequestCount = 1,
            InputTokens = 100,
            ReadTokens = 60,
            MissTokens = 40,
            WriteTokens = 10,
            InputReports = 1,
            ReadReports = 1,
            MissReports = 1,
            WriteReports = 1,
            ComparableRequests = 1,
            ComparableInputTokens = 100,
            ComparableReadTokens = 60
        };
        var text = Json.Write(writer => WireEvents.Data(writer, new CacheUsageChanged(usage)));
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement.GetProperty("data");

        Assert.Equal(40, data.GetProperty("cacheUsage").GetProperty("missTokens").GetInt64());
        Assert.Equal(60m, data.GetProperty("cacheUsage").GetProperty("readRatePercent").GetDecimal());
    }

    [Fact]
    public void Usage_WritesTotals()
    {
        var text = Json.Write(writer => WireWriter.Usage(writer, "usage", new TokenUsage(3, 4, 1)));
        using var document = JsonDocument.Parse(text);

        Assert.Equal(7, document.RootElement.GetProperty("usage").GetProperty("totalTokens").GetInt64());
    }
}
