using System.Text.Json;

using Crystal.Tools;

using CrystalCode.Bridge.Transport;
using CrystalCode.Bridge.Wire;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Approvals.Interfaces;
using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Questions;
using CrystalCode.Engine.Tools.Questions.Interfaces;

namespace CrystalCode.Bridge.Hosting;

/// <summary>
/// One live <see cref="CodingSession"/> behind one ACP session id: the
/// engine front end (observer and prompts), the runner, and the turn
/// tracker prompts wait on. Updates published before the client has the
/// session id are held and sent after the <c>session/new</c> response.
/// </summary>
internal sealed class BridgeSession : ISessionObserver, IApprovalPrompt, IUserPrompt, ISessionChooser, IWorkspaceTrustPrompt
{
    public const string DraftOrigin = "composer-draft";

    private readonly JsonRpcConnection _connection;
    private readonly ClientFeatures _features;
    private readonly object _gate = new();
    private readonly List<Action> _held = [];
    private readonly SessionState _state = new();
    private readonly Dictionary<string, Waiting> _waiting = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _startupReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _workspace;
    private SessionStore? _store;
    private QuickPromptStore? _quickPrompts;
    private ReportCapture? _capture;
    private bool _ready;
    private int _cancelThrough;
    private string? _questionCall;
    private bool _dropReplay;

    public BridgeSession(
        JsonRpcConnection connection,
        ClientFeatures features,
        IReadOnlySet<string> offeredOptions,
        string? acpId = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(offeredOptions);
        _connection = connection;
        _features = features;
        Id = acpId ?? string.Empty;
        Updates = new SessionUpdates(
            Send,
            () => Volatile.Read(ref _workspace),
            features.Notices,
            features.BooleanOptions,
            Attachment,
            features.Compaction,
            SendCrystal,
            offeredOptions,
            extensions: features.Extensions,
            forms: features.Forms,
            untitled: Untitled,
            planOperations: features.Plan);
        Children = new ChildUpdates(
            SendTo,
            child => new SessionUpdates(
                update => SendTo(child, update),
                () => Volatile.Read(ref _workspace),
                features.Notices,
                features.BooleanOptions,
                Attachment,
                features.Compaction,
                offered: offeredOptions,
                planOperations: features.Plan),
            features.Subagents);
    }

    /// <summary>
    /// The ACP session id: the engine id the session opened with. It stays
    /// fixed through <c>/clear</c>, which gives the engine a new id.
    /// </summary>
    public string Id { get; private set; } = string.Empty;

    public CodingSession? Session { get; private set; }

    public SessionRunner? Runner { get; private set; }

    public TurnTracker Turns { get; } = new();

    public SessionUpdates Updates { get; }

    public ChildUpdates Children { get; }

    /// <summary>The reducer behind <c>_crystal/snapshot</c>, fed every event.</summary>
    public SessionSnapshot Snapshot()
    {
        lock (_state)
        {
            return _state.Snapshot();
        }
    }

    public Task Running { get; private set; } = Task.CompletedTask;

    /// <summary>Completes when all held startup updates have been queued for output.</summary>
    public Task StartupReleased => _startupReleased.Task;

    /// <summary>The live workspace root, from the launch and then from chrome.</summary>
    public string? Workspace => Volatile.Read(ref _workspace);

    public void Bind(CodingSession session, string workspace, CrystalHome home)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        ArgumentNullException.ThrowIfNull(home);
        Session = session;
        _store = new SessionStore(home);
        _quickPrompts = new QuickPromptStore(home);
        if (Id.Length == 0)
        {
            Id = session.SessionId;
        }

        Volatile.Write(ref _workspace, workspace);
    }

    /// <summary>
    /// After a turn or a topic change: <c>session_info_update</c> with the
    /// saved title (the topic, else the first user message, as
    /// <c>session/list</c> shows it) and the time.
    /// </summary>
    public void Saved()
    {
        if (Session is { } session && _store is { } store && store.TrySummarize(session.SessionId, out var summary))
        {
            Updates.Saved(summary.Id, summary.Title);
        }
    }

    /// <summary>
    /// Title for an empty topic: the saved first user message, or empty when
    /// the conversation has none. A session with no user text is not given the
    /// list placeholder, which would replace a cleared title with
    /// "compacted conversation".
    /// </summary>
    private string Untitled(string sessionId)
    {
        if (sessionId.Length == 0 || _store is not { } store || !store.TryLoad(sessionId, out var document))
        {
            return string.Empty;
        }

        var text = FirstUser(document.Archive) ?? FirstUser(document.Items);
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string? FirstUser(IReadOnlyList<SessionItemDocument>? items) =>
        items?.FirstOrDefault(static item =>
            string.Equals(item.Kind, "message", StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase))?.Text;

    /// <summary>The F6 catalog in Home, for <c>_crystal/quickPrompts/*</c>.</summary>
    public QuickPromptStore QuickPrompts => _quickPrompts!;

    public bool IsPluginCommand(string text)
    {
        var name = text.Trim().Split(' ', 2)[0].TrimStart('/');
        // SlashMenu appends plugin entries after every built-in, without deduplication.
        return Snapshot().Commands.Skip(SlashCatalog.BuiltIn.Count)
            .Any(command => command.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public bool ResumeNeedsPicker(string argument) =>
        ResumeRequest.TryParse(argument, Workspace!, _store!, out var request, out _)
        && request.Target != ResumeRequest.Kind.Session;

    public Task<(bool Attached, int Number, string? MimeType, string Error)> AttachAsync(
        ResourceKind kind, ReadOnlyMemory<byte> bytes, string? fileName) =>
        Runner!.InvokeAsync(session =>
        {
            var attached = session.TryAttachResource(kind, bytes, fileName, out var attachment, out var error);
            return (attached, attachment.Number, attached ? attachment.MimeType : null, error);
        }, DraftOrigin);

    public Task SyncDraftAsync(SessionContent content) => Runner!.InvokeAsync(session =>
    {
        session.NotifyDraftChanged(content);
        return true;
    }, DraftOrigin);

    /// <summary>Returns the newest draft and ends the request that originally queued it.</summary>
    public Task<SessionContent?> RetractQueuedAsync() => Runner!.InvokeAsync(session =>
    {
        if (!session.TryRetractQueuedContent(out var content, out var origin, transferToCurrentOrigin: true))
        {
            return null;
        }

        lock (_gate)
        {
            if (origin is not null && _waiting.Remove(origin, out var waiting))
            {
                waiting.Retract();
            }
        }

        return content;
    }, DraftOrigin);

    /// <summary>Captures the structured values of the next report of <paramref name="kind"/>.</summary>
    public ReportCapture CaptureReport(string kind)
    {
        var capture = new ReportCapture(kind, done => Interlocked.CompareExchange(ref _capture, null, done));
        Volatile.Write(ref _capture, capture);
        return capture;
    }

    /// <summary>True for the ACP id or the current engine id.</summary>
    public bool Answers(string id) =>
        string.Equals(id, Id, StringComparison.Ordinal)
        || (Session is { } session && string.Equals(id, session.SessionId, StringComparison.Ordinal));

    /// <summary>Starts the input loop. Updates stay held until <see cref="Release"/>.</summary>
    public void Run(Action stopped)
    {
        ArgumentNullException.ThrowIfNull(stopped);
        Runner = new SessionRunner(Session!);
        Running = RunCoreAsync(stopped);
    }

    private async Task RunCoreAsync(Action stopped)
    {
        try
        {
            await Runner!.RunAsync(_stop.Token);
        }
        finally
        {
            stopped();
        }
    }

    /// <summary>The client has the session id; send what was held.</summary>
    public void Release()
    {
        Action[] held;
        lock (_gate)
        {
            _ready = true;
            held = [.. _held];
            _held.Clear();
        }

        foreach (var notify in held)
        {
            notify();
        }

        _startupReleased.TrySetResult();
    }

    /// <summary>
    /// A prompt waits for turn <paramref name="number"/> until the returned
    /// scope is disposed, so a cancel that arrives first still reaches it.
    /// </summary>
    public Waiting Await(string origin, int number)
    {
        var waiting = new Waiting(this, origin, number);
        lock (_gate)
        {
            _waiting.Add(origin, waiting);
        }

        return waiting;
    }

    /// <summary>
    /// <c>session/resume</c> restores without replay, but the engine replays
    /// a resumed archive when it starts. Drop that one replay.
    /// </summary>
    public void DropStartReplay() => Volatile.Write(ref _dropReplay, true);

    /// <summary>The start replay is over; a later <c>/resume</c> replays as usual.</summary>
    public void EndStartReplay() => Volatile.Write(ref _dropReplay, false);

    /// <summary>
    /// <c>session/cancel</c>: interrupt the running turn, and every turn a
    /// waiting prompt was promised, as soon as it starts. A queued follow-up
    /// would otherwise start once the interrupted turn is collected.
    /// </summary>
    public void Cancel() => Cancel(null);

    private void Cancel(Waiting? prompt)
    {
        lock (_gate)
        {
            if (prompt?.Retracted.IsCompleted == true)
            {
                return;
            }

            var promised = _waiting.Count == 0 ? 0 : _waiting.Values.Max(static waiting => waiting.Number);
            _cancelThrough = Math.Max(_cancelThrough, Math.Max(promised, Turns.Started));
        }

        Session?.TryInterrupt();
    }

    public bool CancelRequested(int turn)
    {
        lock (_gate)
        {
            return turn <= _cancelThrough;
        }
    }

    /// <summary>
    /// The last error the engine wrote for input submitted under
    /// <paramref name="origin"/>, such as a refused command. Turn errors carry
    /// no origin and are not reported here.
    /// </summary>
    public string? TakeError(string origin)
    {
        lock (_gate)
        {
            return _errors.Remove(origin, out var text) ? text : null;
        }
    }

    /// <summary>Stops the runner, collects the turn, and closes the session.</summary>
    public async Task<SessionClosure?> CloseAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync();
        }

        await Running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Turns.Abandon();
        var closure = Session is { } session ? await session.CloseAsync(CancellationToken.None) : null;
        return closure;
    }

    public void OnEvent(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        switch (sessionEvent)
        {
            case SessionStarted started:
                Volatile.Write(ref _workspace, started.Chrome.WorkspaceRoot);
                break;
            case ChromeChanged changed:
                Volatile.Write(ref _workspace, changed.Chrome.WorkspaceRoot);
                break;
            case QueueChanged queue when Session?.CurrentOrigin is { } sender:
                // Capture the position synchronously, before another prompt can enqueue.
                lock (_gate)
                {
                    if (_waiting.TryGetValue(sender, out var pending))
                    {
                        pending.Number = Turns.Started + queue.Content.Count;
                    }
                }

                break;
            case TurnStarted:
                Turns.OnTurnStarted();
                if (CancelRequested(Turns.Started))
                {
                    // The turn source exists before TurnStarted is published,
                    // so the turn stops before its first model round.
                    Session?.TryInterrupt();
                }

                break;
            case ErrorWritten error:
                var errorText = error.Failure?.ToDisplayText() ?? error.Text;
                Turns.OnError(errorText, error.Failure);
                if (error.Origin is { } origin)
                {
                    lock (_gate)
                    {
                        _errors[origin] = errorText;
                    }
                }

                if (Session?.TurnTask is { IsFaulted: true })
                {
                    // FinishTurnAsync writes the fault before it clears the
                    // task and returns without TurnFinished.
                    Turns.OnFaulted();
                }

                break;
            case ConversationCleared or HistoryReplayed:
                // /clear and /resume discard queued follow-ups.
                Turns.OnCleared();
                break;
            case ToolCallsIssued calls:
                // The question tool asks through IUserPrompt without its call id.
                Volatile.Write(
                    ref _questionCall,
                    calls.Calls.LastOrDefault(static call => call.Name == QuestionTool.ToolName)?.CallId);
                break;
            default:
                break;
        }

        Volatile.Read(ref _capture)?.Accept(sessionEvent);
        if (sessionEvent is HistoryReplayed && Volatile.Read(ref _dropReplay))
        {
            return;
        }

        SessionStatistics? changedStats;
        lock (_state)
        {
            var previous = _state.Statistics;
            _state.Apply(sessionEvent);
            changedStats = ReferenceEquals(previous, _state.Statistics) ? null : _state.Statistics;
        }

        if (sessionEvent is TurnFinished finished)
        {
            Turns.OnTurnFinished(finished);
        }

        if (sessionEvent is ChildSessionChanged or ChildEventReceived)
        {
            Children.Apply(sessionEvent, Id);
            return;
        }

        Updates.Apply(sessionEvent);
        if (changedStats is not null)
        {
            SendCrystal("_crystal/sessionStats", writer => CrystalWire.SessionStats(writer, changedStats));
        }
    }

    public async ValueTask<ApprovalChoice> AskAsync(
        ToolCall call,
        ToolClassification classification,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        var reusable = classification.AllowsReusableGrant;
        var workspace = Workspace;
        Action<Utf8JsonWriter> request;
        if (Children.TryFind(call, out var child, out var childUpdates))
        {
            if (childUpdates is not null)
            {
                // Subagent sessions: the child's own call, under the child session id.
                childUpdates.EnsureAnnounced(call);
                request = writer => PermissionWire.Request(writer, child.Id, call, classification, review, extendedReview, workspace);
            }
            else
            {
                // Plain ACP: the parent session and its task call.
                var parent = Id;
                request = writer => PermissionWire.ChildRequest(writer, parent, child, call, classification, review, extendedReview);
            }
        }
        else
        {
            Updates.EnsureAnnounced(call);
            var parent = Id;
            request = writer => PermissionWire.Request(writer, parent, call, classification, review, extendedReview, workspace);
        }

        JsonElement response;
        try
        {
            response = await _connection.RequestAsync("session/request_permission", request, cancellationToken);
        }
        catch (JsonRpcException)
        {
            return ApprovalChoice.Deny;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The connection closed while the client was asked.
            return ApprovalChoice.Deny;
        }

        return PermissionWire.Choice(response, reusable, _features.PermissionDenialReason);
    }

    public void NotifyPassed(
        ToolCall call,
        ToolClassification classification,
        ApprovalPassReason reason,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null)
    {
        // The engine publishes ApprovalPassed, which the updates map.
        ArgumentNullException.ThrowIfNull(call);
    }

    public void NotifyReviewing(ToolCall call, ApprovalReviewStage stage)
    {
        // The engine publishes ApprovalReviewing, which the updates map.
        ArgumentNullException.ThrowIfNull(call);
    }

    /// <summary>
    /// The question tool and MCP elicitation as one <c>elicitation/create</c>
    /// form. Without form support, or on anything but a valid accept, the
    /// questions are dismissed and the model gets the dismissed result.
    /// </summary>
    public async ValueTask<QuestionResponse> AskAsync(
        IReadOnlyList<UserQuestion> questions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(questions);
        var dismissed = new QuestionResponse([], true);
        if (!_features.Forms || questions.Count == 0)
        {
            return dismissed;
        }

        var call = Volatile.Read(ref _questionCall);
        var result = await AskFormAsync(writer => FormWire.Questions(writer, Id, call, questions), cancellationToken);
        return result is { } value ? FormWire.Answers(value, questions) : dismissed;
    }

    /// <summary>Resume selection as a form; explicitly refused without forms.</summary>
    public async Task<string?> ChooseAsync(
        IReadOnlyList<SessionSummary> sessions,
        string? currentId,
        bool listWorkspace,
        Func<string, bool> isLocked,
        Func<string, SessionCategory?, string?> move,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (!_features.Forms)
        {
            throw JsonRpcException.Refused("command_refused",
                "The resume picker requires form support. Use /sessions and /resume <id>, or session/list and session/load.");
        }

        if (sessions.Count == 0)
        {
            return null;
        }

        SessionCategory? filter = SessionCategory.Interactive;
        var entries = sessions.ToArray();
        while (true)
        {
            var visible = entries.Where(item => filter is null || item.Category == filter).ToArray();
            var locked = visible.Where(item => item.Id != currentId && isLocked(item.Id))
                .Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var choices = FormWire.SessionChoices(visible, listWorkspace, currentId, locked, filter);
            var result = await AskFormAsync(writer => FormWire.SessionMenu(writer, Id, choices), cancellationToken);
            var choice = result is { } value ? FormWire.Chosen(value, choices.Select(item => item.Id)) : null;
            if (choice is null)
            {
                return null;
            }

            // A slash cannot occur in a saved session id.
            if (choice.StartsWith("/filter/", StringComparison.Ordinal))
            {
                filter = SessionSummary.ParseCategory(choice["/filter/".Length..]);
                continue;
            }

            if (choice != "/move")
            {
                if (locked.Contains(choice))
                {
                    throw JsonRpcException.Refused("command_refused", SessionResume.InUseMessage(choice));
                }

                return choice;
            }

            var targets = choices.Where(item => !item.Id.Contains('/') && !locked.Contains(item.Id)).ToArray();
            var pick = await AskFormAsync(writer => FormWire.MoveTarget(writer, Id, targets), cancellationToken);
            if (pick is not { } selection
                || FormWire.Chosen(selection, targets.Select(item => item.Id)) is not { } target)
            {
                continue;
            }

            var index = Array.FindIndex(entries, item => item.Id == target);
            var selected = entries[index];
            (string Id, string Title)[] destinations =
            [
                ("interactive", "Interactive"), ("automation", "Automation"), ("archived", "Archived"),
                ("default", $"Default ({selected.DefaultCategory})")
            ];
            var destination = await AskFormAsync(writer => FormWire.MoveSession(writer, Id, selected.Title, destinations),
                cancellationToken);
            if (destination is not { } answer
                || FormWire.Chosen(answer, destinations.Select(item => item.Id)) is not { } category)
            {
                continue;
            }

            var next = category == "default" ? null : category;
            if (move(target, SessionSummary.ParseCategory(next)) is { } error)
            {
                throw JsonRpcException.Refused("command_refused", error);
            }

            entries[index] = selected with { CategoryOverride = next };
        }
    }

    /// <summary><c>/child</c> without an id, as a form; declined without forms.</summary>
    public async Task<string?> ChooseChildAsync(IReadOnlyList<ChildSessionDocument> children, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(children);
        if (!_features.Forms || children.Count == 0)
        {
            return null;
        }

        var result = await AskFormAsync(writer => FormWire.Children(writer, Id, children), cancellationToken);
        return result is { } value ? FormWire.Chosen(value, children.Select(static child => child.Id)) : null;
    }

    /// <summary>Creates the sign-in surface for one account provider.</summary>
    public ILoginInteraction CreateLogin(string provider, bool openBrowser) =>
        new BridgeLoginInteraction(this, provider);

    /// <summary>The pasted sign-in address from a form, or null when it was declined.</summary>
    internal async Task<string?> AskLoginAsync(
        string provider,
        IReadOnlyList<string> steps,
        (string Label, Uri Link)? link,
        string prompt,
        CancellationToken cancellationToken)
    {
        var result = await AskFormAsync(
            writer => FormWire.Login(writer, Id, provider, steps, link, prompt),
            cancellationToken);
        return result is { } value ? FormWire.LoginAddress(value) : null;
    }

    internal bool FormsAvailable => _features.Forms;

    internal void ShowText(string text) => Updates.Text(text);

    /// <summary>
    /// Trust inside a running session (<c>/cd</c>, <c>/resume</c> of another
    /// workspace), as a form. Refused without forms.
    /// </summary>
    public async ValueTask<bool> ConfirmAsync(WorkspaceTrustRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_features.Forms)
        {
            return false;
        }

        var result = await AskFormAsync(writer => FormWire.Trust(writer, Id, null, request), cancellationToken);
        return result is { } value && FormWire.Trusted(value);
    }

    /// <summary>The form result, or null when the client failed, closed, or the turn ended.</summary>
    private async Task<JsonElement?> AskFormAsync(Action<Utf8JsonWriter> form, CancellationToken cancellationToken)
    {
        return await AskFormAsync(_connection, form, cancellationToken);
    }

    /// <inheritdoc cref="AskFormAsync(Action{Utf8JsonWriter}, CancellationToken)"/>
    internal static async Task<JsonElement?> AskFormAsync(
        JsonRpcConnection connection,
        Action<Utf8JsonWriter> form,
        CancellationToken cancellationToken)
    {
        try
        {
            return await connection.RequestAsync("elicitation/create", form, cancellationToken);
        }
        catch (JsonRpcException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)? Attachment(ResourceKind kind, int number) =>
        Session?.GetAttachment(kind, number);

    private void Send(Action<Utf8JsonWriter> update)
        => SendTo(null, update);

    /// <summary>
    /// Sends one update under <paramref name="sessionId"/>, or the ACP id when
    /// null. Updates are held, in order, until the client has the session id.
    /// </summary>
    private void SendTo(string? sessionId, Action<Utf8JsonWriter> update) =>
        Enqueue(() => _connection.Notify("session/update", writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("sessionId", sessionId ?? Id);
            writer.WritePropertyName("update");
            update(writer);
            writer.WriteEndObject();
        }));

    /// <summary>A <c>_crystal/*</c> notification in the <c>session/update</c> envelope.</summary>
    private void SendCrystal(string method, Action<Utf8JsonWriter> fields)
    {
        if (!_features.Extensions)
        {
            // A client that never opted in sees plain ACP.
            return;
        }

        Enqueue(() => _connection.Notify(method, writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("sessionId", Id);
            fields(writer);
            writer.WriteEndObject();
        }));
    }

    private void Enqueue(Action notify)
    {
        lock (_gate)
        {
            if (!_ready)
            {
                _held.Add(notify);
                return;
            }
        }

        notify();
    }

    private void Release(string origin)
    {
        lock (_gate)
        {
            _waiting.Remove(origin);
        }
    }

    public sealed class Waiting(BridgeSession session, string origin, int number) : IDisposable
    {
        private readonly TaskCompletionSource _retracted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Number { get; set; } = number;

        public Task Retracted => _retracted.Task;

        public void Retract() => _retracted.TrySetResult();

        public void Cancel() => session.Cancel(this);

        public void Dispose() => session.Release(origin);
    }
}
