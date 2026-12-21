using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Version;
using CrystalCode.Server.Hosting;
using CrystalCode.Server.Interactions;
using CrystalCode.Server.Security;
using CrystalCode.Server.Wire;

namespace CrystalCode.Server.Endpoints;

/// <summary>
/// Every HTTP route the server exposes. Each route checks its scope, then
/// calls the session through <see cref="SessionRunner"/> under the client's
/// origin, or a direct session method for the operations Ctrl+C makes from
/// any thread. The routes hold no product logic.
/// </summary>
public static class ServerEndpoints
{
    /// <summary>Route names exposed by <c>/info</c>.</summary>
    public static IReadOnlyList<string> Operations { get; } =
    [
        "GET /health", "GET /info", "GET /snapshot", "GET /session/stats", "GET /stats", "GET /events",
        "POST /input", "POST /interrupt", "POST /recall", "POST /queue/retract", "POST /mode", "POST /verbose", "PUT /draft",
        "POST /resources/{kind}", "GET /resources/{kind}/{number}", "GET /quick-prompts", "POST /quick-prompts/{name}/send",
        "POST /side/cancel", "POST /side/clear", "GET /children", "GET /children/{id}", "GET /export",
        "GET /interactions", "POST /interactions/{id}", "POST /auth/ticket", "GET /auth/tokens",
        "POST /auth/tokens", "DELETE /auth/tokens/{id}", "POST /shutdown",
        "GET /sessions", "PUT /sessions/{id}/category", "GET /models", "GET /options", "GET /agents", "GET /skills", "GET /mcp",
        "GET /plugins", "GET /bash/previews", "GET /tasks", "GET /tasks/{id}/logs", "PUT /options/{id}",
        "GET /estimators", "GET /estimator", "PUT /estimator", "POST /estimator/estimate",
        "GET /estimator/statistics", "DELETE /estimator/statistics",
        "GET /pursue", "GET /pursue/checks", "GET /pursue/checks/{id}",
        "GET /pursue/configuration", "PUT /pursue/limits/{name}"
    ];

    public static void Map(IEndpointRouteBuilder app, ServerContext server)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(server);

        app.MapGet("/health", () => Json.Ok(writer =>
        {
            writer.WriteString("state", server.Session.State);
            writer.WriteString("startedUtc", server.Session.StartedUtc);
        }));

        app.MapGet("/info", (HttpContext context) => Json.Ok(writer =>
        {
            writer.WriteString("product", "Crystal Code");
            writer.WriteStartObject("build");
            Build(writer, server.Runtime.Build);
            writer.WriteEndObject();
            writer.WriteString("state", server.Session.State);
            writer.WriteString("startedUtc", server.Session.StartedUtc);
            WireWriter.Optional(writer, "error", server.Session.Failure);
            WireWriter.Optional(writer, "sessionId", server.Session.Session?.SessionId);
            WireWriter.Optional(writer, "workspace", server.Session.Launch?.Workspace);
            writer.WriteString("scope", ServerScopes.Name(AccessGuard.Scope(context)));
            writer.WriteBoolean("authentication", server.Options.AuthenticationEnabled);
            WireWriter.Strings(writer, "operations", Operations);
            WireWriter.Strings(writer, "sessionCategories",
                Enum.GetNames<SessionCategory>().Select(static name => name.ToLowerInvariant()));
            WireWriter.Strings(writer, "eventTypes", WireEvents.SessionTypes.Values
                .Where(static type => type != "stream")
                .Concat(WireEvents.StreamTypes.Values)
                .Concat(ServerEventTypes)
                .Order(StringComparer.Ordinal));
            WireWriter.Strings(writer, "interactionKinds", InteractionKind.All);
            WireWriter.Strings(writer, "slashCommands", SlashCatalog.BuiltIn
                .Where(spec => spec.Verb != SessionVerb.Attach).Select(spec => spec.Name));
        }));

        app.MapGet("/snapshot", (HttpContext context) =>
        {
            var client = AccessGuard.Client(context);
            return Results.Text(Json.Write(writer =>
                server.Session.Hub.WriteSnapshot(writer, (inner, snapshot) =>
                    SnapshotWriter.Write(inner, snapshot, server.Session.State, server.Session.Broker.Pending, client))),
                "application/json",
                Encoding.UTF8);
        });

        app.MapGet("/session/stats", () => Json.Ok(server.Session.Hub.WriteStatistics));

        app.MapGet("/events", EventStream.HandleAsync(server));

        app.MapPost("/input", (HttpContext context, CancellationToken token) =>
            Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                SessionInputResult result;
                if (body.TryGetProperty("content", out var parts))
                {
                    if (body.TryGetProperty("text", out _) || ContentInput.Read(parts) is not { } content)
                    {
                        return RequestOutcome.Error(400, "Send content as an array of text and attachment parts, or send text alone.");
                    }

                    result = await runner.SubmitAsync(content, client);
                }
                else if (Json.String(body, "text") is { } text)
                {
                    var commandText = text.Replace(AttachmentMarkerText.Prefix.ToString(), string.Empty, StringComparison.Ordinal);
                    var needed = ServerScopes.ForInput(commandText);
                    if (needed > AccessGuard.Scope(context))
                    {
                        return RequestOutcome.Error(403, $"This command needs the {ServerScopes.Name(needed)} scope.");
                    }

                    var isCommand = SessionCommand.TryParse(commandText.Trim(), out var command);
                    if (isCommand && command.Verb == SessionVerb.Attach)
                    {
                        return RequestOutcome.Error(400, "Upload attachments through POST /resources/{kind}.");
                    }

                    result = isCommand || string.IsNullOrWhiteSpace(commandText)
                        ? await runner.SubmitAsync(commandText, client)
                        : await runner.SubmitAsync(SessionContent.Literal(text.Trim()), client);
                }
                else
                {
                    return RequestOutcome.Error(400, "Send content or text. An empty text string releases the queue.");
                }

                return RequestOutcome.Ok(Json.Write(writer =>
                {
                    writer.WriteBoolean("accepted", result.Accepted);
                    writer.WriteBoolean("pending", result.Pending);
                    WireWriter.Optional(writer, "error", result.Error);
                    writer.WriteBoolean("turnActive", result.TurnActive);
                    writer.WriteBoolean("quit", result.Quit);
                }));
            }));

        app.MapPost("/interrupt", (HttpContext context) =>
            Direct(context, server, ServerScope.Operate, session => Json.Ok(writer =>
                writer.WriteBoolean("interrupted", session.TryInterrupt()))));

        app.MapPost("/recall", (HttpContext context) =>
            Direct(context, server, ServerScope.Operate, session => Json.Ok(writer =>
                writer.WriteBoolean("recalled", session.TryRecall()))));

        app.MapPost("/queue/retract", (HttpContext context, CancellationToken token) =>
            Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                var content = await runner.InvokeAsync(
                    static session => session.TryRetractQueuedContent(out var value, out _, transferToCurrentOrigin: true) ? value : null,
                    client);
                return RequestOutcome.Ok(Json.Write(writer =>
                {
                    writer.WriteBoolean("retracted", content is not null);
                    if (content is not null)
                    {
                        WireWriter.MessageContent(writer, content);
                    }
                    else
                    {
                        writer.WriteNull("text");
                    }
                }));
            }));

        app.MapPost("/mode", (HttpContext context, CancellationToken token) =>
            Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                var action = Json.String(body, "action")?.Trim().ToLowerInvariant();
                var name = Json.String(body, "name");
                if (action is not ("cycle" or "toggle-plan" or "set") || (action == "set" && string.IsNullOrWhiteSpace(name)))
                {
                    return RequestOutcome.Error(400, "action must be cycle, toggle-plan, or set with a name.");
                }

                var error = await runner.InvokeAsync(session =>
                {
                    switch (action)
                    {
                        case "cycle":
                            session.CycleMode();
                            return null;
                        case "toggle-plan":
                            session.TogglePlan();
                            return null;
                        default:
                            return session.TrySetMode(name!, out var modeError) ? null : modeError;
                    }
                }, client);
                return error is null
                    ? RequestOutcome.Ok(Json.Write(writer => ModeFields(writer, runner.Session)))
                    : RequestOutcome.Error(400, error);
            }));

        app.MapPost("/verbose", (HttpContext context, CancellationToken token) =>
            Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                var target = Json.String(body, "target");
                var enabled = Json.Boolean(body, "enabled");
                if (!Enum.TryParse<VerboseTarget>(target, ignoreCase: true, out var parsed)
                    || !Enum.IsDefined(parsed)
                    || enabled is null)
                {
                    return RequestOutcome.Error(400,
                        "target must be tools, commands, results, calls, approvals, review, or thinking, and enabled must be true or false.");
                }

                await runner.InvokeAsync(session =>
                {
                    session.SetVerbose(parsed, enabled.Value);
                    return true;
                }, client);
                return RequestOutcome.Ok(Json.Write(writer => writer.WriteBoolean("enabled", enabled.Value)));
            }));

        app.MapPut("/draft", (HttpContext context, CancellationToken token) =>
            Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                if (!body.TryGetProperty("content", out var parts) || ContentInput.Read(parts) is not { } draft)
                {
                    return RequestOutcome.Error(400, "content must be an array of text and attachment parts.");
                }

                await runner.InvokeAsync(session =>
                {
                    session.NotifyDraftChanged(draft);
                    return true;
                }, client);
                return RequestOutcome.Ok("{}");
            }));

        AttachmentEndpoints.Map(app, server);
        SessionEndpoints.Map(app, server);
        QueryEndpoints.Map(app, server);
        AuthEndpoints.Map(app, server);
    }

    public static IReadOnlyList<string> ServerEventTypes { get; } =
    [
        "session.stats.changed", "server.state", "server.closing", "interaction.opened", "interaction.resolved", "interaction.cancelled", "resync"
    ];

    internal static void ModeFields(Utf8JsonWriter writer, CodingSession session)
    {
        writer.WriteBoolean("planMode", session.PlanMode);
        writer.WriteString("mode", session.CustomMode ?? (session.PlanMode ? "plan" : "work"));
        WireWriter.Pending(writer, "pending", session.PendingSettings);
    }

    internal static IResult Direct(
        HttpContext context,
        ServerContext server,
        ServerScope scope,
        Func<CodingSession, IResult> action)
    {
        if (AccessGuard.Scope(context) < scope)
        {
            return Json.Problem(403, $"This request needs the {ServerScopes.Name(scope)} scope.");
        }

        return server.Session.Session is { } session
            ? action(session)
            : Json.Problem(503, "The session is not ready.");
    }

    /// <summary>
    /// Runs a state-changing request once per <c>clientRequestId</c>, after
    /// the scope check, with the body parsed.
    /// </summary>
    internal static async Task<IResult> Mutate(
        HttpContext context,
        ServerContext server,
        ServerScope scope,
        CancellationToken cancellationToken,
        Func<JsonElement, SessionRunner, string, Task<RequestOutcome>> action)
    {
        if (AccessGuard.Scope(context) < scope)
        {
            return Json.Problem(403, $"This request needs the {ServerScopes.Name(scope)} scope.");
        }

        if (server.Session.Runner is not { } runner)
        {
            return Json.Problem(503, "The session is not ready.");
        }

        var (body, error) = await Json.ReadAsync(context.Request, cancellationToken);
        if (error is not null)
        {
            return Json.Problem(400, error);
        }

        var client = AccessGuard.Client(context);
        try
        {
            var outcome = await server.Requests.RunOnceAsync(
                client,
                Json.String(body, "clientRequestId"),
                () => action(body, runner, client));
            return outcome.Problem is not null
                ? Json.Problem(outcome.Status, outcome.Problem)
                : Results.Text(outcome.Json ?? "{}", "application/json", Encoding.UTF8, outcome.Status);
        }
        catch (InvalidOperationException exception)
        {
            return Json.Problem(409, exception.Message);
        }
        catch (ArgumentException exception)
        {
            return Json.Problem(400, exception.Message);
        }
        catch (OperationCanceledException)
        {
            return Json.Problem(503, "The session is closing.");
        }
    }

    private static void Build(Utf8JsonWriter writer, BuildIdentity build)
    {
        WireWriter.Optional(writer, "crystalCode", build.ProductRevision);
        WireWriter.Optional(writer, "crystal", build.LibraryRevision);
        WireWriter.Optional(writer, "sdk", build.SdkVersion);
        WireWriter.Optional(writer, "configuration", build.Configuration);
        WireWriter.Optional(writer, "runtime", build.Runtime);
        WireWriter.Optional(writer, "os", build.OperatingSystem);
    }

    internal static void WriteBuild(Utf8JsonWriter writer, BuildIdentity build) => Build(writer, build);
}
