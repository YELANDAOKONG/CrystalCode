using System.Globalization;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Server.Hosting;
using CrystalCode.Server.Security;
using CrystalCode.Server.Wire;

namespace CrystalCode.Server.Endpoints;

/// <summary>
/// Structured views of what the session lists as text through slash
/// commands: saved sessions, models, options, Agents, skills, MCP servers,
/// plugins, and background tasks, plus <c>PUT /options/{id}</c>, which runs
/// the option's own slash command. Each goes through
/// <see cref="SessionRunner"/>, so it sees a consistent session.
/// </summary>
internal static class QueryEndpoints
{
    public static void Map(IEndpointRouteBuilder app, ServerContext server)
    {
        app.MapGet("/stats", async Task<IResult> (HttpContext context) =>
        {
            var query = context.Request.Query;
            string? Text(string name) => query.TryGetValue(name, out var value) ? value.ToString() : null;
            int? Number(string name)
            {
                if (Text(name) is not { } text)
                {
                    return null;
                }

                return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                    ? number : throw new ArgumentException(name + " must be an integer.");
            }

            try
            {
                var scope = Text("scope");
                var days = Number("days");
                var topTools = Number("topTools");
                var kind = Text("kind");
                var offset = Number("offset");
                var limit = Number("limit");
                return await Query(context, server,
                    session => session.GetStats(scope, days, topTools, kind, offset, limit), WireWriter.StatsPage);
            }
            catch (ArgumentException exception)
            {
                return Json.Problem(400, exception.Message);
            }
        });

        app.MapGet("/sessions", async Task<IResult> (HttpContext context) =>
        {
            var all = string.Equals(context.Request.Query["all"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
            var category = context.Request.Query["category"].ToString();
            if (category.Length > 0 && SessionSummary.ParseCategory(category) is null)
            {
                return Json.Problem(400, "Invalid session category.");
            }

            return await Query(context, server, session => session.ListSavedSessions(all), (writer, sessions) =>
            {
                writer.WriteStartArray("sessions");
                foreach (var saved in sessions)
                {
                    if (category.Length > 0 && saved.Category != category)
                    {
                        continue;
                    }

                    writer.WriteStartObject();
                    writer.WriteString("id", saved.Id);
                    writer.WriteString("workspace", saved.Workspace);
                    writer.WriteString("mode", saved.Mode);
                    WireWriter.Date(writer, "createdUtc", saved.CreatedUtc);
                    WireWriter.Date(writer, "updatedUtc", saved.UpdatedUtc);
                    writer.WriteNumber("userTurns", saved.UserTurns);
                    writer.WriteString("source", saved.Source);
                    writer.WriteString("category", saved.Category);
                    writer.WriteString("defaultCategory", saved.DefaultCategory);
                    writer.WriteString("preview", saved.Preview);
                    WireWriter.Optional(writer, "topic", saved.Topic);
                    writer.WriteBoolean("current", saved.Current);
                    writer.WriteBoolean("open", saved.Open);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            });
        });

        app.MapPut("/sessions/{id}/category", (HttpContext context, string id, CancellationToken token) =>
            ServerEndpoints.Mutate(context, server, ServerScope.Admin, token, async (body, runner, client) =>
            {
                if (!body.TryGetProperty("category", out var value))
                {
                    return RequestOutcome.Error(400, "category is required.");
                }

                var category = value.ValueKind == JsonValueKind.String ? SessionSummary.ParseCategory(value.GetString()) : null;
                if (category is null && value.ValueKind != JsonValueKind.Null)
                {
                    return RequestOutcome.Error(400, "category must be interactive, automation, archived, or null.");
                }

                var error = await runner.InvokeAsync(session => session.MoveSession(id, category), client);
                return error is null ? RequestOutcome.Ok("{}") : RequestOutcome.Error(409, error);
            }));

        app.MapGet("/models", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => (Models: session.ListModels(), Pending: session.PendingSettings), static (writer, value) =>
            {
                writer.WriteStartArray("models");
                foreach (var model in value.Models)
                {
                    writer.WriteStartObject();
                    writer.WriteString("provider", model.Provider);
                    writer.WriteString("model", model.Model);
                    writer.WriteString("protocol", model.Protocol);
                    writer.WriteBoolean("current", model.Current);
                    writer.WriteBoolean("credentialReady", model.CredentialReady);
                    writer.WriteStartArray("contextWindows");
                    foreach (var window in model.ContextWindows)
                    {
                        writer.WriteNumberValue(window);
                    }

                    writer.WriteEndArray();
                    writer.WriteBoolean("thinking", model.Thinking);
                    writer.WriteBoolean("thinkingCanDisable", model.ThinkingCanDisable);
                    WireWriter.Strings(writer, "thinkingEfforts", model.ThinkingEfforts);
                    WireWriter.Strings(writer, "serviceTiers", model.ServiceTiers);
                    WireWriter.Strings(writer, "speeds", model.Speeds);
                    writer.WriteBoolean("imageInput", model.ImageInput);
                    Number(writer, "maxTokens", model.MaxTokens);
                    writer.WriteString("type", model.Type);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                WireWriter.Pending(writer, "pending", value.Pending);
            }));

        app.MapGet("/estimators", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListEstimators(), EstimatorWire.List));
        app.MapGet("/estimator", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.GetEstimator(), EstimatorWire.Status));
        app.MapGet("/estimator/statistics", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.GetEstimatorStatistics(), EstimatorWire.Statistics));
        app.MapPut("/estimator", (HttpContext context, CancellationToken token) =>
            ServerEndpoints.Mutate(context, server, ServerScope.Admin, token, async (body, runner, client) =>
            {
                var choice = EstimatorWire.Selection(body);
                var status = await runner.InvokeAsync(session => session.SetEstimator(choice), client);
                return RequestOutcome.Ok(Json.Write(writer => EstimatorWire.Status(writer, status)));
            }));
        app.MapDelete("/estimator/statistics", (HttpContext context, CancellationToken token) =>
            ServerEndpoints.Mutate(context, server, ServerScope.Admin, token, async (_, runner, client) =>
            {
                var stats = await runner.InvokeAsync(session => session.ResetEstimatorStatistics(), client);
                return RequestOutcome.Ok(Json.Write(writer => EstimatorWire.Statistics(writer, stats)));
            }));
        app.MapPost("/estimator/estimate", async Task<IResult> (HttpContext context, CancellationToken token) =>
        {
            if (AccessGuard.Scope(context) < ServerScope.Operate)
            {
                return Json.Problem(403, "This request needs the operate scope.");
            }

            var (body, error) = await Json.ReadAsync(context.Request, token);
            if (error is not null)
            {
                return Json.Problem(400, error);
            }

            try
            {
                return await Query(context, server, session => EstimatorWire.Estimate(session, body), EstimatorWire.Count);
            }
            catch (ArgumentException exception)
            {
                return Json.Problem(400, exception.Message);
            }
        });

        app.MapGet("/options", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => (Options: session.ListOptions(), Pending: session.PendingSettings), static (writer, value) =>
            {
                WireWriter.Options(writer, "options", value.Options);
                WireWriter.Pending(writer, "pending", value.Pending);
            }));

        app.MapPut("/options/{id}", (HttpContext context, string id, CancellationToken token) =>
            ServerEndpoints.Mutate(context, server, ServerScope.Operate, token, async (body, runner, client) =>
            {
                if (!body.TryGetProperty("value", out var value))
                {
                    return RequestOutcome.Error(400, "value is required.");
                }

                var option = (await runner.InvokeAsync(static session => session.ListOptions(), client))
                    .FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
                if (option is null)
                {
                    return RequestOutcome.Error(404, "No such option  " + id);
                }

                var command = OptionCommand(option, value);
                if (command is null)
                {
                    return RequestOutcome.Error(400, "value is not offered for " + option.Name + ".");
                }

                var needed = ServerScopes.ForInput(command);
                if (needed > AccessGuard.Scope(context))
                {
                    return RequestOutcome.Error(403, $"This option needs the {ServerScopes.Name(needed)} scope.");
                }

                var result = await runner.SubmitAsync(command, client);
                if (!result.Accepted)
                {
                    return RequestOutcome.Error(409, result.Error!);
                }

                var (options, pending) = await runner.InvokeAsync(
                    static session => (session.ListOptions(), session.PendingSettings), client);
                return RequestOutcome.Ok(Json.Write(writer =>
                {
                    writer.WriteBoolean("pending", result.Pending);
                    WireWriter.Options(writer, "options", options);
                    WireWriter.Pending(writer, "pendingSettings", pending);
                }));
            }));

        app.MapGet("/agents", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListAgents(), static (writer, report) =>
            {
                writer.WriteBoolean("enabled", report.Enabled);
                writer.WriteNumber("concurrency", report.Concurrency);
                writer.WriteStartObject("limits");
                Number(writer, "modelCalls", report.MaximumModelCalls);
                Number(writer, "toolCalls", report.MaximumToolCalls);
                Number(writer, "durationSeconds", report.MaximumDurationSeconds);
                writer.WriteEndObject();
                writer.WriteStartArray("agents");
                foreach (var agent in report.Agents)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", agent.Name);
                    writer.WriteString("description", agent.Description);
                    writer.WriteBoolean("custom", agent.Custom);
                    writer.WriteStartObject("model");
                    WireWriter.Optional(writer, "provider", agent.Provider);
                    WireWriter.Optional(writer, "model", agent.Model);
                    WireWriter.Optional(writer, "thinking", agent.Thinking);
                    Number(writer, "context", agent.Context);
                    WireWriter.Optional(writer, "tier", agent.Tier);
                    WireWriter.Optional(writer, "speed", agent.Speed);
                    writer.WriteEndObject();
                    if (agent.Tools is { } tools)
                    {
                        WireWriter.Strings(writer, "tools", tools);
                    }
                    else
                    {
                        writer.WriteNull("tools");
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                WireWriter.Strings(writer, "notes", report.Notes);
            }));

        app.MapGet("/skills", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListSkills(), static (writer, report) =>
            {
                writer.WriteBoolean("enabled", report.Enabled);
                writer.WriteStartArray("skills");
                foreach (var skill in report.Skills)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", skill.Name);
                    writer.WriteString("description", skill.Description);
                    writer.WriteString("source", skill.Source);
                    writer.WriteString("location", skill.Location);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }));

        app.MapGet("/mcp", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListMcp(), static (writer, report) =>
            {
                writer.WriteBoolean("enabled", report.Enabled);
                writer.WriteStartArray("servers");
                foreach (var mcp in report.Servers)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", mcp.Name);
                    writer.WriteString("source", mcp.Source);
                    writer.WriteString("transport", mcp.Transport);
                    writer.WriteString("status", mcp.Status);
                    WireWriter.Strings(writer, "tools", mcp.Tools);
                    writer.WriteString("error", mcp.Error);
                    writer.WriteBoolean("enabled", mcp.Enabled);
                    writer.WriteBoolean("effective", mcp.Effective);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                WireWriter.Strings(writer, "notes", report.Notes);
            }));

        app.MapGet("/plugins", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListPlugins(), static (writer, report) =>
            {
                writer.WriteBoolean("enabled", report.Enabled);
                writer.WriteStartArray("plugins");
                foreach (var plugin in report.Plugins)
                {
                    writer.WriteStartObject();
                    writer.WriteString("directory", plugin.Directory);
                    writer.WriteString("source", plugin.Source);
                    WireWriter.Optional(writer, "name", plugin.Name);
                    if (plugin.Enabled is bool enabled)
                    {
                        writer.WriteBoolean("enabled", enabled);
                    }
                    else
                    {
                        writer.WriteNull("enabled");
                    }

                    writer.WriteBoolean("effective", plugin.Effective);
                    writer.WriteBoolean("loaded", plugin.Loaded);
                    writer.WriteNumber("tools", plugin.Tools);
                    writer.WriteNumber("commands", plugin.Commands);
                    writer.WriteNumber("hooks", plugin.Hooks);
                    writer.WriteString("error", plugin.Error);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                WireWriter.Strings(writer, "notes", report.Notes);
            }));

        app.MapGet("/bash/previews", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListBashPreviews(), static (writer, previews) =>
            {
                writer.WriteStartArray("previews");
                foreach (var preview in previews)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", preview.Id);
                    writer.WriteBoolean("background", preview.Background);
                    writer.WriteString("text", preview.Text);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }));

        app.MapGet("/tasks", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.ListBackgroundTasks(), static (writer, tasks) =>
            {
                writer.WriteStartArray("tasks");
                foreach (var task in tasks)
                {
                    writer.WriteStartObject();
                    WireWriter.BackgroundTask(writer, task);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }));

        app.MapGet("/pursue", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.GetPursue(),
                static (writer, state) => WireWriter.Pursue(writer, "pursue", state)));

        app.MapGet("/pursue/configuration", async Task<IResult> (HttpContext context) =>
            await Query(context, server, static session => session.GetPursueConfiguration(),
                static (writer, configuration) => WireWriter.PursueConfiguration(writer, configuration)));

        app.MapPut("/pursue/limits/{name}", (HttpContext context, string name, CancellationToken token) =>
            ServerEndpoints.Mutate(context, server, ServerScope.Admin, token, async (body, runner, client) =>
            {
                if (!body.TryGetProperty("value", out var value)
                    || value.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null)
                    || value.ValueKind == JsonValueKind.Number && !value.TryGetInt32(out _))
                {
                    return RequestOutcome.Error(400, "value must be an integer or null for unlimited.");
                }

                if (!PursueLimitCommand.TryCreate(name, value.ValueKind == JsonValueKind.Null ? null : value.GetInt32(),
                        out var command, out var error))
                {
                    return RequestOutcome.Error(400, error);
                }

                var result = await runner.SubmitAsync(command, client);
                if (!result.Accepted)
                {
                    return RequestOutcome.Error(409, result.Error!);
                }

                var configuration = await runner.InvokeAsync(static session => session.GetPursueConfiguration(), client);
                return RequestOutcome.Ok(Json.Write(writer => WireWriter.PursueConfiguration(writer, configuration)));
            }));

        app.MapGet("/pursue/checks", async Task<IResult> (HttpContext context) =>
        {
            if (!TryInt(context.Request.Query["after"].ToString(), 0, out var after)
                || !TryInt(context.Request.Query["limit"].ToString(), 50, out var limit)
                || after < 0 || limit is < 1 or > 100)
            {
                return Json.Problem(400, "after must be non-negative and limit must be between 1 and 100.");
            }

            return await Query(context, server, session => session.ListPursueChecks(after, limit),
                static (writer, page) => WireWriter.PursuePage(writer, page));
        });

        app.MapGet("/pursue/checks/{id}", async Task<IResult> (HttpContext context, string id) =>
        {
            var failure = Guard(context, server, out var runner);
            if (failure is not null)
            {
                return failure;
            }

            var check = await runner!.InvokeAsync(session => session.GetPursueCheck(id), AccessGuard.Client(context));
            return check is null ? Json.Problem(404, "No matching pursue check.")
                : Json.Ok(writer => WireWriter.WritePursueCheck(writer, "check", check));
        });

        app.MapGet("/tasks/{id}/logs", async Task<IResult> (HttpContext context, string id) =>
        {
            if (!TryInt(context.Request.Query["offset"].ToString(), 0, out var offset)
                || !TryInt(context.Request.Query["limit"].ToString(), WorkspaceLimits.MaximumBackgroundLogCharacters, out var limit))
            {
                return Json.Problem(400, "offset and limit must be integers.");
            }

            var failure = Guard(context, server, out var runner);
            if (failure is not null)
            {
                return failure;
            }

            var (exists, read, log) = await runner!.InvokeAsync(session =>
            {
                var known = session.ListBackgroundTasks().Any(task => string.Equals(task.TaskId, id, StringComparison.Ordinal));
                var ok = session.TryReadBackgroundTaskLog(id, offset, limit, out var value);
                return (known, ok, value);
            }, AccessGuard.Client(context));
            if (!exists)
            {
                return Json.Problem(404, log.Text);
            }

            if (!read)
            {
                return Json.Problem(log.OffsetExpired ? 410 : 400, log.Text);
            }

            return Json.Ok(writer =>
            {
                writer.WriteString("text", log.Text);
                writer.WriteNumber("nextOffset", log.NextOffset);
                writer.WriteBoolean("hasMore", log.HasMore);
            });
        });
    }

    /// <summary>
    /// The slash command an option offers for <paramref name="value"/>: a
    /// listed value as a string, or true and false for a switch. Null when
    /// the option does not offer it, including a value with no command.
    /// </summary>
    private static string? OptionCommand(SessionOption option, JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.True when option.IsSwitch => "on",
            JsonValueKind.False when option.IsSwitch => "off",
            JsonValueKind.String => value.GetString(),
            _ => null
        };
        var match = option.Values.FirstOrDefault(entry => string.Equals(entry.Value, text, StringComparison.Ordinal));
        return match is null || match.Command.Length == 0 ? null : match.Command;
    }

    private static async Task<IResult> Query<T>(
        HttpContext context,
        ServerContext server,
        Func<CodingSession, T> read,
        Action<Utf8JsonWriter, T> write)
    {
        var failure = Guard(context, server, out var runner);
        if (failure is not null)
        {
            return failure;
        }

        try
        {
            var value = await runner!.InvokeAsync(read, AccessGuard.Client(context));
            return Json.Ok(writer => write(writer, value));
        }
        catch (InvalidOperationException)
        {
            return Json.Problem(503, "The session is closing.");
        }
    }

    private static IResult? Guard(HttpContext context, ServerContext server, out SessionRunner? runner)
    {
        runner = server.Session.Runner;
        if (AccessGuard.Scope(context) < ServerScope.Observe)
        {
            return Json.Problem(403, "This request needs the observe scope.");
        }

        return runner is null ? Json.Problem(503, "The session is not ready.") : null;
    }

    private static void Number(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is int number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static bool TryInt(string text, int fallback, out int value)
    {
        if (text.Length == 0)
        {
            value = fallback;
            return true;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
