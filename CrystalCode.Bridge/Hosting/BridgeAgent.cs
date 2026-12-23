using System.Globalization;
using System.Text.Json;

using CrystalCode.Bridge.Prompts;
using CrystalCode.Bridge.Transport;
using CrystalCode.Bridge.Transport.Interfaces;
using CrystalCode.Bridge.Wire;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Launch;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Bridge.Hosting;

/// <summary>
/// The ACP Agent side of one connection. It answers <c>initialize</c>, the
/// session lifecycle (<c>new</c>, <c>load</c>, <c>resume</c>, <c>list</c>,
/// <c>close</c>), <c>session/prompt</c>, <c>session/cancel</c>, and the mode
/// and config option setters, and holds at most one live session. Opening,
/// replacing, and closing that session are serialized; prompts, cancels, and
/// setters run beside them.
/// </summary>
internal sealed class BridgeAgent : IJsonRpcHandler
{
    public const int ProtocolVersion = 1;

    private static readonly TimeSpan AuthenticationPollInterval = TimeSpan.FromSeconds(2);
    private readonly BridgeOptions _options;
    private readonly JsonRpcConnection _connection;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly TaskCompletionSource _initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _authenticationGate = new();
    private LaunchAuthenticationStatus? _lastAuthentication;
    private ClientFeatures _features = ClientFeatures.None;
    private BridgeSession? _active;
    private long _prompts;

    public BridgeAgent(BridgeOptions options, JsonRpcConnection connection)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connection);
        _options = options;
        _connection = connection;
    }

    public async Task<JsonRpcReply> HandleRequestAsync(
        JsonElement id,
        string method,
        JsonElement parameters,
        CancellationToken cancellationToken) =>
        method switch
        {
            "initialize" => Initialize(parameters),
            "auth/status" => AuthenticationStatus(),
            "session/new" => await OpenAsync(id, Setup(parameters, resume: false), cancellationToken),
            "session/load" => await OpenAsync(id, Setup(parameters, resume: true) with { Replay = true }, cancellationToken),
            "session/resume" => await OpenAsync(id, Setup(parameters, resume: true), cancellationToken),
            // The RFD method and its extension name; neither is in the stable
            // schema. The branch is active when this answers, with its history
            // replayed first, as /fork shows it.
            "session/fork" or "_crystal/session/fork" =>
                await OpenAsync(id, Setup(parameters, resume: true) with { Fork = true, Replay = true }, cancellationToken),
            "session/list" => List(parameters),
            "_crystal/session/set_category" => await SetCategoryAsync(parameters, cancellationToken),
            "session/set_title" => await SetTitleAsync(parameters, cancellationToken),
            "session/prompt" => await PromptAsync(parameters, cancellationToken),
            "session/set_mode" => await SetModeAsync(parameters, cancellationToken),
            "session/set_config_option" => await SetOptionAsync(parameters, cancellationToken),
            "session/close" => await CloseAsync(parameters, cancellationToken),
            _ when method.StartsWith("_crystal/", StringComparison.Ordinal) =>
                await Extensions.HandleAsync(method, await ActiveAsync(parameters, cancellationToken), parameters, _features, NextOrigin()),
            _ => throw new JsonRpcException(JsonRpcErrorCode.MethodNotFound, "Method not found: " + PromptContent.OneLine(method))
        };

    public Task HandleNotificationAsync(string method, JsonElement parameters)
    {
        if (method == "session/cancel"
            && JsonParams.OptionalString(parameters, "sessionId") is { } id
            && Volatile.Read(ref _active) is { } active
            && active.Answers(id))
        {
            active.Cancel();
        }

        // Other notifications, including unknown extensions, are ignored.
        return Task.CompletedTask;
    }

    public async Task ShutdownAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            await CloseActiveAsync();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task WatchAuthenticationAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _initialized.Task.WaitAsync(cancellationToken);
            using var timer = new PeriodicTimer(AuthenticationPollInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                lock (_authenticationGate)
                {
                    var current = SessionLauncher.ReadAuthenticationStatus(_options.Launch.Options);
                    if (_lastAuthentication is { } previous
                        && current.State == previous.State
                        && (current.State != LaunchAuthenticationState.Authenticated || current.ActiveProvider == previous.ActiveProvider)
                        && current.CredentialedProviders.SequenceEqual(previous.CredentialedProviders))
                    {
                        continue;
                    }

                    _connection.Notify("auth/status_update", writer => AuthenticationWire.Write(writer, current));
                    _lastAuthentication = current;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The connection owns the lifetime of this watch.
        }
    }

    private JsonRpcReply AuthenticationStatus() => new(writer =>
    {
        var current = SessionLauncher.ReadAuthenticationStatus(_options.Launch.Options);
        AuthenticationWire.Write(writer, current);
        _lastAuthentication = current;
    }, QueueGate: _authenticationGate);

    private JsonRpcReply Initialize(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("protocolVersion", out var version)
            || !version.TryGetInt32(out _))
        {
            throw JsonRpcException.InvalidParams("protocolVersion must be an integer.");
        }

        _features = ClientFeatures.Read(parameters);
        var authentication = SessionLauncher.ReadAuthenticationStatus(_options.Launch.Options);
        var agentVersion = _options.Version;
        return new JsonRpcReply(writer =>
        {
            // Every client version gets v1, the only version implemented.
            writer.WriteStartObject();
            writer.WriteNumber("protocolVersion", ProtocolVersion);
            writer.WriteStartObject("agentInfo");
            writer.WriteString("name", "crystal-code");
            writer.WriteString("title", "Crystal Code");
            writer.WriteString("version", agentVersion);
            writer.WriteEndObject();
            writer.WriteStartArray("authMethods");
            writer.WriteEndArray();
            writer.WriteStartObject("agentCapabilities");
            writer.WriteBoolean("loadSession", true);
            writer.WriteStartObject("auth");
            writer.WriteStartObject("status");
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartObject("promptCapabilities");
            writer.WriteBoolean("image", true);
            writer.WriteBoolean("audio", true);
            writer.WriteBoolean("embeddedContext", true);
            writer.WriteEndObject();
            writer.WriteStartObject("mcpCapabilities");
            writer.WriteBoolean("http", true);
            writer.WriteBoolean("sse", true);
            writer.WriteEndObject();
            writer.WriteStartObject("sessionCapabilities");
            foreach (var capability in new[] { "list", "resume", "close", "additionalDirectories", "title" })
            {
                writer.WriteStartObject(capability);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteStartObject("_meta");
            writer.WriteStartObject("crystal");
            writer.WriteStartArray("extensions");
            foreach (var extension in Extensions.Methods)
            {
                writer.WriteStringValue(extension);
            }

            writer.WriteEndArray();
            writer.WriteBoolean("loadAcrossCwd", true);
            writer.WriteBoolean("mutableWorkspace", true);
            writer.WriteBoolean("permissionDenialReason", true);
            writer.WriteString("fork", "rfd");
            writer.WriteStartArray("eventKinds");
            foreach (var kind in Extensions.Notifications)
            {
                writer.WriteStringValue(kind);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }, () =>
        {
            _lastAuthentication ??= authentication;
            _initialized.TrySetResult();
        }, QueueGate: _authenticationGate);
    }

    private SessionSetup Setup(JsonElement parameters, bool resume)
    {
        var cwd = JsonParams.OptionalString(parameters, "cwd");
        if (cwd is not null && !Path.IsPathFullyQualified(cwd))
        {
            throw JsonRpcException.InvalidParams("cwd must be an absolute path.");
        }

        var roots = new List<string>();
        if (JsonParams.OptionalArray(parameters, "additionalDirectories") is { } additional)
        {
            foreach (var entry in additional.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.String || !Path.IsPathFullyQualified(entry.GetString()!))
                {
                    throw JsonRpcException.InvalidParams("Each additional directory must be an absolute path.");
                }

                roots.Add(entry.GetString()!);
            }
        }

        var servers = McpServerWire.Read(JsonParams.OptionalArray(parameters, "mcpServers"));
        if (!resume)
        {
            return new SessionSetup(cwd, servers, roots);
        }

        var id = JsonParams.RequiredString(parameters, "sessionId");
        return new SessionSetup(cwd, servers, roots, id);
    }

    private async Task<JsonRpcReply> OpenAsync(JsonElement requestId, SessionSetup setup, CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            // ACP may name the session by its ACP id; the engine stores the
            // id it has now, which /clear may have changed.
            var resumeId = setup.ResumeId is { } named && Volatile.Read(ref _active) is { } current && current.Answers(named)
                ? current.Session!.SessionId
                : setup.ResumeId;
            await CloseActiveAsync();
            var bridge = await StartAsync(requestId, setup with { ResumeId = resumeId }, cancellationToken);
            Volatile.Write(ref _active, bridge);
            var id = bridge.Id;
            // A fork answers like session/new: the branch has its own new id.
            var resumed = setup.ResumeId is not null && !setup.Fork;
            return new JsonRpcReply(
                writer =>
                {
                    writer.WriteStartObject();
                    if (!resumed)
                    {
                        writer.WriteString("sessionId", id);
                    }

                    bridge.Updates.WriteConfiguration(writer);
                    writer.WriteEndObject();
                },
                setup.Replay ? null : bridge.Release);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<BridgeSession> StartAsync(JsonElement requestId, SessionSetup setup, CancellationToken cancellationToken)
    {
        var request = _options.Launch with
        {
            Source = SessionSource.Bridge,
            Workspace = setup.Cwd ?? _options.Launch.Workspace,
            Space = setup.Cwd is null && _options.Launch.Space,
            Resume = setup.ResumeId is not null,
            ResumeTarget = setup.ResumeId,
            Trust = SessionTrustCheck.Prompt,
            PersistSelection = true,
            AdditionalRoots = setup.AdditionalRoots,
            Fork = setup.Fork
        };
        var trust = _features.Forms ? new LaunchTrustPrompt(_connection, requestId) : null;
        var prepared = await SessionLauncher.PrepareAsync(request, trust, chooser: null, cancellationToken);
        if (prepared.Launch is not { } launch)
        {
            throw prepared.Failure switch
            {
                SessionLaunchFailureKind.TrustNeedsOperator => JsonRpcException.Refused("trust_refused", UntrustedText(setup.Cwd)),
                SessionLaunchFailureKind.Declined => JsonRpcException.Refused(
                    "trust_refused",
                    "The directory was not trusted, so the session was not opened."),
                _ when setup.ResumeId is not null && prepared.Error.StartsWith("Session not found", StringComparison.Ordinal) =>
                    JsonRpcException.NotFound(prepared.Error),
                // A bad additional root is the client's parameter, not an engine refusal.
                _ when setup.AdditionalRoots.Count > 0 && IsRootError(prepared.Error) =>
                    JsonRpcException.InvalidParams(prepared.Error),
                _ => JsonRpcException.Refused(
                    "launch_refused",
                    prepared.Error.Length > 0 ? prepared.Error : "The session could not be opened.")
            };
        }

        foreach (var note in launch.Notes)
        {
            await _options.Diagnostics.WriteLineAsync(note);
        }

        // A resumed session keeps the ACP id the client knows it by; a fork
        // takes the new engine id.
        var bridge = new BridgeSession(_connection, _features, _options.OfferedOptions, setup.Fork ? null : setup.ResumeId);
        CodingSession session;
        try
        {
            session = launch.CreateSession(
                new SessionFrontEnd(bridge, bridge, bridge, bridge, bridge)
                {
                    ChooseChildAsync = bridge.ChooseChildAsync,
                    CreateLoginInteraction = bridge.CreateLogin,
                    McpServers = setup.McpServers
                },
                _options.Plugins);
        }
        catch (Exception exception) when (IsSetupFailure(exception))
        {
            throw JsonRpcException.Refused("launch_refused", exception.Message);
        }

        bridge.Bind(session, launch.Workspace, launch.Home);
        if (setup.Replay)
        {
            // session/load streams the history before it answers.
            bridge.Release();
        }
        else if (setup.ResumeId is not null)
        {
            bridge.DropStartReplay();
        }

        try
        {
            await session.StartAsync(cancellationToken);
            if (launch.Mode is not null && !session.TrySetMode(launch.Mode, out var modeError))
            {
                throw JsonRpcException.Refused("launch_refused", modeError);
            }
        }
        catch (Exception exception) when (IsSetupFailure(exception))
        {
            await session.CloseAsync(CancellationToken.None);
            throw JsonRpcException.Refused("launch_refused", exception.Message);
        }
        catch
        {
            await session.CloseAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            bridge.EndStartReplay();
        }

        bridge.Run(() => _ = CloseIfActiveAsync(bridge));
        return bridge;
    }

    private static bool IsRootError(string error) =>
        error.StartsWith("Additional directory not found", StringComparison.Ordinal)
        || error.StartsWith("An additional directory must be outside the workspace", StringComparison.Ordinal)
        || error.StartsWith("Each additional directory", StringComparison.Ordinal)
        || error.Equals("Credential directories cannot be granted access.", StringComparison.Ordinal);

    private static bool IsSetupFailure(Exception exception) =>
        exception is (ArgumentException and not ArgumentNullException)
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException;

    private string UntrustedText(string? cwd)
    {
        var directory = Path.GetFullPath(cwd ?? _options.Launch.Workspace ?? _options.Launch.WorkingDirectory);
        return "The directory " + directory + " is not trusted. Run crystal in that directory once and trust it, "
            + "or leave bridge workspace trust off (the default).";
    }

    private JsonRpcReply List(JsonElement parameters)
    {
        var cwd = JsonParams.OptionalString(parameters, "cwd");
        if (cwd is not null && !Path.IsPathFullyQualified(cwd))
        {
            throw JsonRpcException.InvalidParams("cwd must be an absolute path.");
        }

        var cursor = JsonParams.OptionalString(parameters, "cursor");
        var store = SessionLauncher.OpenSessionStore(_options.Launch.Options, out var bridge);
        var category = bridge.SessionListCategory;
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("_meta", out var meta)
            && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("crystal", out var crystal)
            && crystal.ValueKind == JsonValueKind.Object && crystal.TryGetProperty("category", out var filter))
        {
            category = filter.ValueKind == JsonValueKind.Null ? null
                : JsonParams.RequiredString(crystal, "category") switch
                {
                    "all" => null,
                    var value => SessionSummary.ParseCategory(value)
                        ?? throw JsonRpcException.InvalidParams("Invalid session category.")
                };
        }

        var sessions = store.List(cwd);
        if (category is not null)
        {
            sessions = sessions.Where(session => session.Category == category).ToArray();
        }

        var current = Volatile.Read(ref _active)?.Session?.SessionId;
        return new JsonRpcReply(writer => SessionList.Write(writer, sessions, cursor, current, store.IsLocked,
            summary => OutsideRoots(store, summary)));
    }

    private SessionStore OpenSessionStore() => SessionLauncher.OpenSessionStore(_options.Launch.Options);

    private async Task<JsonRpcReply> SetCategoryAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var id = JsonParams.RequiredString(parameters, "sessionId");
        if (!parameters.TryGetProperty("category", out var value))
        {
            throw JsonRpcException.InvalidParams("category is required.");
        }

        SessionCategory? category = value.ValueKind == JsonValueKind.Null ? null
            : SessionSummary.ParseCategory(JsonParams.RequiredString(parameters, "category"))
                ?? throw JsonRpcException.InvalidParams("Invalid session category.");
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            string? error;
            if (Volatile.Read(ref _active) is { } active && active.Session?.SessionId == id)
            {
                await active.StartupReleased.WaitAsync(cancellationToken);
                error = await active.Runner!.InvokeAsync(session =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (session.SessionId != id)
                    {
                        throw JsonRpcException.NotFound("The session is not active.");
                    }

                    return session.MoveSession(session.SessionId, category);
                });
            }
            else
            {
                error = OpenSessionStore().Move(id, category);
            }

            if (error is not null)
            {
                throw JsonRpcException.Refused("command_refused", error);
            }

            return new JsonRpcReply(writer =>
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            });
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<JsonRpcReply> SetTitleAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var id = JsonParams.RequiredString(parameters, "sessionId");
        var title = JsonParams.RequiredString(parameters, "title");
        var normalized = SessionTopic.Normalize(title)
            ?? throw JsonRpcException.InvalidParams("title must contain text.");
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (Volatile.Read(ref _active) is { } active && active.Answers(id))
            {
                await active.StartupReleased.WaitAsync(cancellationToken);
                await active.Runner!.InvokeAsync(session =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!active.Answers(id))
                    {
                        throw JsonRpcException.NotFound("The session is not active.");
                    }

                    if (!session.TrySetTitle(title, out var refused))
                    {
                        throw JsonRpcException.Refused("command_refused", refused);
                    }

                    return true;
                });
            }
            else if (!OpenSessionStore().TrySetTitle(id, title, out var error))
            {
                throw error is null
                    ? JsonRpcException.NotFound("The session was not found.")
                    : JsonRpcException.Refused("command_refused", error);
            }

            return new JsonRpcReply(writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("title", normalized);
                writer.WriteEndObject();
            });
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>The saved write rules outside the session's workspace.</summary>
    private static IReadOnlyList<string> OutsideRoots(SessionStore store, SessionSummary summary)
    {
        if (!store.TryLoad(summary.Id, out var document))
        {
            return [];
        }

        var root = Path.TrimEndingDirectorySeparator(summary.Workspace) + Path.DirectorySeparatorChar;
        return [.. document.Access
            .Where(rule => rule.Mode == "write"
                && !(rule.Path + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.Ordinal))
            .Select(static rule => rule.SourcePath ?? rule.Path)];
    }

    private async Task<JsonRpcReply> SetModeAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var bridge = await ActiveAsync(parameters, cancellationToken);
        var mode = JsonParams.RequiredString(parameters, "modeId");
        var option = bridge.Updates.OfferedOptions.FirstOrDefault(static option => option.Id == "mode");
        if (option?.FindSelectableValue(mode) is null)
        {
            throw JsonRpcException.InvalidParams("modeId is not one of the available modes.");
        }

        await ApplyOptionAsync(bridge, option.Id, mode);
        return JsonRpcReply.Empty;
    }

    private async Task<JsonRpcReply> SetOptionAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var bridge = await ActiveAsync(parameters, cancellationToken);
        var id = JsonParams.RequiredString(parameters, "configId");
        if (!parameters.TryGetProperty("value", out var value))
        {
            throw JsonRpcException.InvalidParams("value is required.");
        }

        var option = bridge.Updates.OfferedOptions.FirstOrDefault(option => option.Id == id)
            ?? throw JsonRpcException.InvalidParams("configId is not a config option of this session.");
        var selected = option.FindSelectableValue(
            value.ValueKind == JsonValueKind.String ? value.GetString() : null,
            value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null)
            ?? throw JsonRpcException.InvalidParams("value is not offered for " + option.Name + ".");
        await ApplyOptionAsync(bridge, option.Id, selected.Value);
        return new JsonRpcReply(writer =>
        {
            writer.WriteStartObject();
            ConfigWire.Options(writer, "configOptions", bridge.Updates.OfferedOptions, _features.BooleanOptions);
            writer.WriteEndObject();
        });
    }

    private static async Task ApplyOptionAsync(BridgeSession bridge, string id, string value)
    {
        SessionSettingResult result;
        try
        {
            result = await bridge.Runner!.SetOptionAsync(id, value);
        }
        catch (InvalidOperationException)
        {
            throw JsonRpcException.NotFound("The session is not active.");
        }

        if (result.Error is { } refused)
        {
            throw result.InvalidValue
                ? JsonRpcException.InvalidParams(refused)
                : JsonRpcException.Refused("command_refused", refused);
        }
    }

    private string NextOrigin() =>
        "prompt-" + Interlocked.Increment(ref _prompts).ToString(CultureInfo.InvariantCulture);

    private async Task<JsonRpcReply> PromptAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var bridge = await ActiveAsync(parameters, cancellationToken);
        if (JsonParams.OptionalArray(parameters, "prompt") is not { } prompt || prompt.GetArrayLength() == 0)
        {
            throw JsonRpcException.InvalidParams("prompt must be a non-empty array of content blocks.");
        }

        // Each prompt has an independent origin. Cleanup preserves entries
        // accepted into the queue and releases everything else for this origin.
        var origin = NextOrigin();
        var runner = bridge.Runner!;
        var claimed = new HashSet<SessionAttachmentPart>();
        try
        {
            return await SubmitPromptAsync(bridge, runner, prompt, origin, claimed, cancellationToken);
        }
        finally
        {
            try
            {
                if (claimed.Count > 0)
                {
                    await runner.InvokeAsync(session =>
                    {
                        foreach (var attachment in claimed)
                        {
                            session.TryTransferDraftAttachments(new SessionContent([attachment]), origin);
                        }

                        return true;
                    }, BridgeSession.DraftOrigin);
                }

                await runner.InvokeAsync(session =>
                {
                    session.NotifyDraftChanged(new SessionContent([]));
                    return true;
                }, origin);
            }
            catch (Exception exception) when (exception is InvalidOperationException or OperationCanceledException)
            {
                // Closing the session releases its drafts.
            }
        }
    }

    private async Task<JsonRpcReply> SubmitPromptAsync(
        BridgeSession bridge,
        SessionRunner runner,
        JsonElement prompt,
        string origin,
        HashSet<SessionAttachmentPart> claimed,
        CancellationToken cancellationToken)
    {
        var content = await PromptContent.ReadAsync(
            prompt,
            bytes => runner.InvokeAsync(session => Attached(session.TryAttachImage(bytes, out var image, out var error), image, error), origin),
            path => runner.InvokeAsync(session => Attached(session.TryAttachImageFile(path, out var image, out var error), image, error), origin),
            (kind, data, fileName) => runner.InvokeAsync(session =>
                session.TryAttachResource(kind, data, fileName, out var attachment, out var error)
                    ? new PromptAttachmentResult(new SessionAttachmentPart(kind, attachment.Number), string.Empty)
                    : new PromptAttachmentResult(null, error), origin),
            (kind, path) => runner.InvokeAsync(session =>
            {
                var (attachment, error) = session.TryAttachResourceFile(kind, path);
                return new PromptAttachmentResult(attachment, error);
            }, origin),
            _features.Extensions ? async reference =>
            {
                if (claimed.Contains(reference))
                {
                    return true;
                }

                if (!await runner.InvokeAsync(session =>
                        session.TryTransferDraftAttachments(new SessionContent([reference]), BridgeSession.DraftOrigin), origin))
                {
                    return false;
                }

                claimed.Add(reference);
                return true;
            } : null);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(content.Content.Text)
            && !content.Content.Parts.OfType<SessionAttachmentPart>().Any())
        {
            throw JsonRpcException.InvalidParams("prompt has no content.");
        }

        foreach (var warning in content.Warnings)
        {
            bridge.Updates.Warn(warning);
        }

        var command = SessionCommand.TryParse(content.Content.Text.Trim(), out var parsed);
        var pluginCommand = command && bridge.IsPluginCommand(content.Content.Text);
        if (command && !pluginCommand && CommandUnavailable(bridge, parsed) is { } unavailable)
        {
            throw JsonRpcException.Refused("command_refused", unavailable);
        }

        var quickSend = command && !pluginCommand && parsed.Verb == SessionVerb.Quick
            && parsed.Argument.StartsWith("send ", StringComparison.OrdinalIgnoreCase)
            && parsed.Argument[5..].Trim().Length > 0;
        var turnInput = !command || quickSend;
        var clears = bridge.Turns.Clears;
        var before = bridge.Turns.Started;
        var busy = bridge.Session!.TurnActive;
        var target = before + 1;
        using var waiting = turnInput ? bridge.Await(origin, target) : null;
        // A $/cancel_request for this prompt cancels its turn like session/cancel.
        // A retracted prompt already has an outcome, even before its reply is sent.
        using var cancel = cancellationToken.Register(waiting is null ? bridge.Cancel : waiting.Cancel);

        SessionInputResult result;
        try
        {
            result = command
                ? await runner.SubmitAsync(content.Content.Text, origin)
                : await runner.SubmitAsync(content.Content, origin);
        }
        catch (InvalidOperationException)
        {
            throw JsonRpcException.NotFound("The session is not active.");
        }

        var refused = bridge.TakeError(origin);
        var startedTurn = bridge.Turns.Started > before;
        var queued = turnInput && result.Accepted && result.Queued;
        if (refused is not null && !startedTurn)
        {
            throw JsonRpcException.Refused(command ? "command_refused" : "turn_failed", refused);
        }

        if (result.Quit || (command && !turnInput && busy) || (!startedTurn && !queued))
        {
            // A command that started no turn, or /quit: its output already went out.
            cancellationToken.ThrowIfCancellationRequested();
            return Reply(TurnWire.EndTurn, null);
        }

        using var commandWaiting = waiting is null ? bridge.Await(origin, target) : null;
        if (queued && waiting is not null)
        {
            target = waiting.Number;
        }

        var turn = bridge.Turns.Turn(target, clears);
        if (waiting is not null)
        {
            await Task.WhenAny(turn, waiting.Retracted);
            if (waiting.Retracted.IsCompleted)
            {
                return Reply(TurnWire.Cancelled, null);
            }
        }

        var outcome = await turn;
        cancellationToken.ThrowIfCancellationRequested();
        var cancelled = bridge.CancelRequested(target);
        if (outcome.Abandoned)
        {
            return Reply(cancelled ? TurnWire.Cancelled : TurnWire.EndTurn, null);
        }

        if (outcome.Finished is not { } finished)
        {
            return cancelled
                ? Reply(TurnWire.Cancelled, null)
                : throw JsonRpcException.Refused("turn_failed", Failure(outcome.Error), writer =>
                    WriteFailure(writer, outcome.Failure));
        }

        bridge.Saved();
        var stop = cancelled ? TurnWire.Cancelled : TurnWire.StopReason(finished.Result.StopReason);
        if (stop is null)
        {
            var kind = finished.Result.StopReason == TurnStopReason.ContextOverflow ? "context_overflow" : "turn_failed";
            throw JsonRpcException.Refused(kind, Failure(outcome.Error), writer =>
            {
                TurnWire.Crystal(writer, finished);
                WriteFailure(writer, outcome.Failure);
            });
        }

        return Reply(stop, finished);
    }

    private string? CommandUnavailable(BridgeSession bridge, SessionCommand command) => command.Verb switch
    {
        SessionVerb.Btw when !_features.Extensions =>
            "Side questions require Crystal extensions so their answers can be displayed. Enable clientCapabilities._meta.crystal.extensions.",
        SessionVerb.Child when !_features.Extensions =>
            "Full child inspection requires Crystal extensions. Child task progress remains available on the parent task call.",
        SessionVerb.Child when !_features.Forms && command.Argument.Length == 0 =>
            "The child picker requires form support. Use _crystal/children/list and _crystal/children/get, or /child <id>.",
        SessionVerb.Resume when !_features.Forms && bridge.ResumeNeedsPicker(command.Argument) =>
            "The resume picker requires form support. Use /sessions and /resume <id>, or session/list and session/load.",
        SessionVerb.Attach => "Send attachments as ACP content blocks.",
        SessionVerb.Edit => "The full-screen editor is terminal-only. Edit the prompt in your editor's composer before sending it.",
        _ => null
    };

    private static PromptAttachmentResult Attached(bool attached, ImageAttachment? image, string error) =>
        attached ? new PromptAttachmentResult(new SessionAttachmentPart(ResourceKind.Image, image!.Number), string.Empty)
            : new PromptAttachmentResult(null, error);

    private static string Failure(string? error) =>
        string.IsNullOrWhiteSpace(error) ? "The turn failed." : error;

    private static void WriteFailure(Utf8JsonWriter writer, Engine.Events.TurnFailureDetails? failure)
    {
        if (failure is null)
        {
            return;
        }

        writer.WriteStartObject("failure");
        writer.WriteString("summary", failure.Summary);
        if (failure.HttpStatusCode is int statusCode)
        {
            writer.WriteNumber("httpStatusCode", statusCode);
        }

        JsonText.Optional(writer, "errorCode", failure.ErrorCode);
        writer.WriteString("message", failure.Message);
        JsonText.Optional(writer, "providerMessage", failure.ProviderMessage);
        writer.WriteEndObject();
    }

    private static JsonRpcReply Reply(string stopReason, Engine.Events.TurnFinished? finished) =>
        new(writer => TurnWire.Response(writer, stopReason, finished));

    private async Task<JsonRpcReply> CloseAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var bridge = await ActiveAsync(parameters, cancellationToken);
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (ReferenceEquals(Volatile.Read(ref _active), bridge))
            {
                await CloseActiveAsync();
            }
        }
        finally
        {
            _lifecycle.Release();
        }

        return JsonRpcReply.Empty;
    }

    /// <summary>The session named by <c>sessionId</c>; any other id is <c>-32002</c>.</summary>
    private async Task<BridgeSession> ActiveAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        var id = JsonParams.RequiredString(parameters, "sessionId");
        if (Volatile.Read(ref _active) is { } active && active.Answers(id))
        {
            // The client can read the open response before its send callback releases the startup updates.
            await active.StartupReleased.WaitAsync(cancellationToken);
            if (ReferenceEquals(Volatile.Read(ref _active), active))
            {
                return active;
            }
        }

        throw JsonRpcException.NotFound("The session is not active.");
    }

    /// <summary>The runner stopped on its own, after /quit: the session ends.</summary>
    private async Task CloseIfActiveAsync(BridgeSession bridge)
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (ReferenceEquals(Volatile.Read(ref _active), bridge))
            {
                await CloseActiveAsync();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Closes the active session. The caller holds the lifecycle gate.</summary>
    private async Task CloseActiveAsync()
    {
        var active = Interlocked.Exchange(ref _active, null);
        if (active is null)
        {
            return;
        }

        var closure = await active.CloseAsync();
        if (closure is { Saved: true })
        {
            await _options.Diagnostics.WriteLineAsync("Session " + closure.SessionId + " saved.");
        }
    }
}
