
using Spectre.Console;
using Spectre.Console.Rendering;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;
using CrystalCode.Display.Cards;
using CrystalCode.Display.Composer;
using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Display.Transcript;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Terminal.Approvals;

namespace CrystalCode.Terminal;

/// <summary>
/// Fullscreen session shell. Alternate buffer, not AnsiConsole.Live.
/// </summary>
public sealed partial class SessionRenderer : IDisposable
{
    private const int DragPollMilliseconds = 10;
    private const int PollMilliseconds = 40;
    private const int EscapeHoldMilliseconds = 50;
    private static readonly TimeSpan InputModeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PaintBudget = TimeSpan.FromMilliseconds(33);
    private readonly object _gate = new();
    private readonly TranscriptLog _log = new();
    private TerminalSyntaxCache? _syntaxCache;
    private long _syntaxGeneration;

    internal void BindSyntax(TerminalSyntaxCache cache)
    {
        lock (_gate)
        {
            _syntaxCache = cache;
            _log.SyntaxTokens = cache.LookupTokens;
            _log.SyntaxRequested = (language, text) => cache.GetTokens(language, text);
            _log.InvalidateCache();
        }
    }

    internal bool RefreshSyntax()
    {
        lock (_gate)
        {
            return RefreshSyntaxUnlocked();
        }
    }

    private bool RefreshSyntaxUnlocked()
    {
        if (_syntaxCache?.ConsumeRefresh() != true)
        {
            return false;
        }

        var generation = _syntaxCache.Generation;
        _log.InvalidateCache(requestSyntax: generation != _syntaxGeneration);
        _syntaxGeneration = generation;
        return true;
    }
    private readonly ComposerBuffer _composer = new();
    private readonly ShellChrome _chrome = new();
    private readonly List<string> _modalOverlay = [];
    private readonly List<ComposerDraft> _queueItems = [];
    private string[] _childRows = [];
    private IReadOnlyList<ChildSessionDocument> _childSessions = [];

    internal string? ChildFocus { get; private set; }

    internal IReadOnlyList<ChildSessionDocument> ChildSessions
    {
        get
        {
            lock (_gate)
            {
                return _childSessions;
            }
        }
    }
    private readonly List<TodoBarItem> _todoItems = [];
    private IRenderable? _overlayWidget;
    private readonly List<SlashOption> _slashOptions = [];
    private readonly ScreenPainter _painter = new();
    private readonly ScrollAnchor _scrollAnchor = new();
    private readonly InputDecoder _decoder = new();
    private AlternateScreen? _screen;
    private SlashPicker? _picker;
    private QuickPromptPicker? _quickPicker;
    private ResumePicker? _resumePicker;
    private bool _quickOpenRequested;
    private bool _quickSubmission;
    private FullScreenEditor? _editor;

    public Func<CancellationToken, Task<QuickPromptCatalog>>? LoadQuickPromptsAsync { get; set; }
    public Func<string, CancellationToken, Task>? QueueQuickPromptAsync { get; set; }
    private string? _streamKind;
    private readonly ReasoningStreamText _reasoningText = new();
    private readonly StreamToolNames _toolNames = new();
    private readonly Dictionary<string, string> _toolCallNames = new(StringComparer.Ordinal);
    private DateTimeOffset? _turnStarted;
    internal DateTimeOffset? ReplayTime
    {
        get => _chrome.ReplayTime;
        set => _chrome.ReplayTime = value;
    }

    private DateTimeOffset EventTime => ReplayTime ?? DateTimeOffset.UtcNow;
    private bool _rebuildingView;
    private DateTimeOffset _lastPaint;
    private int _scrollBack;
    private int _paintedWidth;
    private int _paintedHeight;
    private DateTimeOffset _inputModesAt;
    private bool _composerPaused;
    private bool _suppressInterruptedNote;
    private bool _showEstimatedTokens;
    private bool _showTodoBar = true;
    private int _todoBarRows = TodoBar.MaximumVisible;
    private int _streamedTokens;
    private TokenUsage? _lastUsage;
    private (long Tokens, bool Estimated)? _statusContext;
    private TokenUsage? _cumulativeUsage;
    private DateTimeOffset? _retryUntil;
    private int _retryAttempt;
    private bool _attachmentPasteRequested;
    private bool _fullPageOverlay;
    private int _pageScroll;
    private int _overlayScroll;
    private int _overlayFollowRow = -1;
    private const int MaxSideRows = 12;
    private SideQuestionSnapshot? _side;
    private bool _sideOpen;
    private int _sideIndex;
    private int _sideScroll;
    private bool _sideStick = true;
    private bool _sideClearRequested;
    private bool _sideCancelRequested;
    private bool _sideSuspended;
    private bool _pluginStatusDirty;
    private int _sideSpinnerFrame;
    private DateTimeOffset _sideSpinnerAt;
    private bool _startupPage;
    private readonly List<string> _startupItems = [];
    private int _startupFrame;
    private DateTimeOffset _startupSpinnerAt;
    private bool _holdSubmission;
    private PursuePage? _pursuePage;
    private bool? _bashSidebarOverride;
    internal BashTaskPage? BashPage { get; private set; }
    internal Func<BashTaskPage>? CreateBashPage { get; set; }
    internal Func<string, CancellationToken, Task<bool>>? StopBashAsync { get; set; }
    private PursueState? _pursue;
    private readonly ShellChrome _pursueChrome = new();
    private DateTimeOffset? _pursueRetryUntil;
    private int _pursueRetryAttempt;

    internal Func<PursueConfiguration>? PursueConfiguration { get; set; }
    internal bool PursuePageOpen => _pursuePage is not null;

    internal void SetPursue(PursueState? state)
    {
        lock (_gate)
        {
            UpdatePursueChrome(state);
            _pursuePage?.Update(state);
            if (state?.Status != PursueStatus.Active)
            {
                _pursueChrome.Progress = string.Empty;
                _pursueRetryUntil = null;
            }

            PaintUnlocked(force: true);
        }
    }

    internal void ResetPursue()
    {
        lock (_gate)
        {
            UpdatePursueChrome(null);
            _pursuePage = null;
            _pursueChrome.Progress = string.Empty;
            _pursueRetryUntil = null;
        }
    }

    private void UpdatePursueChrome(PursueState? state)
    {
        _pursue = state;
        _chrome.PursueStatus = state switch
        {
            null => string.Empty,
            { Status: PursueStatus.Active, Phase: not PursuePhase.None } =>
                "Pursue " + DisplayCase.Token(PursueState.PhaseToken(state.Phase)),
            _ => "Pursue " + DisplayCase.Token(PursueState.StatusToken(state.Status))
        };
        _chrome.PursueChecks = state?.Checks;
        _chrome.PursueContinuations = state?.Continuations;
    }

    internal void SetPursueProgress(string caption)
    {
        lock (_gate)
        {
            _pursueRetryUntil = null;
            _pursueChrome.Progress = caption;
            PaintUnlocked(force: false);
        }
    }

    internal void SetPursueRetry(SessionRetryAttempt attempt)
    {
        lock (_gate)
        {
            _pursueRetryUntil = DateTimeOffset.UtcNow + attempt.Delay;
            _pursueRetryAttempt = attempt.Attempt;
            _pursueChrome.Progress = ProgressText.Retrying(attempt.Attempt, attempt.Delay);
        }
    }

    internal void ShowPursueError(string text)
    {
        lock (_gate)
        {
            _pursuePage?.ShowError(text);
        }
    }

    internal void ShowPursuePage()
    {
        lock (_gate)
        {
            BashPage = null;
            _pursuePage = new PursuePage();
            _pursuePage.Update(_pursue);
            _picker = null;
            PaintUnlocked(force: true);
        }
    }

    internal bool CloseInspector()
    {
        lock (_gate)
        {
            if ((_pursuePage is null && BashPage is null) || _composerPaused || _overlayWidget is not null || _modalOverlay.Count > 0)
            {
                return false;
            }

            _pursuePage = null;
            BashPage = null;
            PaintUnlocked(force: true);
            return true;
        }
    }

    internal IReadOnlyList<PaintLine> PursueFrame(int width, int height)
    {
        lock (_gate)
        {
            return PursueFrameUnlocked(width, height, DateTimeOffset.UtcNow);
        }
    }

    private IReadOnlyList<PaintLine> PursueFrameUnlocked(int width, int height, DateTimeOffset now)
    {
        if (_pursueRetryUntil is { } until)
        {
            _pursueChrome.ReplaceProgress(ProgressText.Retrying(_pursueRetryAttempt, until - now));
        }

        _pursueChrome.TickSpinner(now);
        var progress = ChildViewActive ? _pursueChrome.ProgressLine(width) : _chrome.ProgressLine(width);
        return _pursuePage?.Paint(width, height, PursueConfiguration?.Invoke(), progress) ?? [];
    }

    /// <summary>
    /// True while operator tools or plugins load in a live session. The
    /// composer stays editable, but Enter, F6, and F7 do nothing, so a
    /// keystroke never becomes a queued turn or an error and the draft stays.
    /// </summary>
    internal bool HoldSubmission
    {
        get
        {
            lock (_gate)
            {
                return _holdSubmission;
            }
        }
        set
        {
            lock (_gate)
            {
                _holdSubmission = value;
            }
        }
    }

    /// <summary>The rows the startup page lists, oldest first.</summary>
    internal IReadOnlyList<string> StartupItems
    {
        get
        {
            lock (_gate)
            {
                return [.. _startupItems];
            }
        }
    }

    /// <summary>
    /// Adds one row to the startup page. Returns false when the page is not
    /// shown, so the caller can report the item on the progress row instead.
    /// </summary>
    internal bool TryAddStartupItem(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            if (!_startupPage)
            {
                return false;
            }

            _startupItems.Add(item);
            PaintUnlocked(force: true);
            return true;
        }
    }

    public int ContextWindow { get; set; }

    public Action<DisplayInput.VerboseToggle>? OnVerboseToggled { get; set; }

    public Func<CancellationToken, Task<IReadOnlyList<SessionAttachmentPart>>>? PasteAttachmentsAsync { get; set; }

    public Action<SessionContent>? OnComposerEdited { get; set; }

    public Action? OnSideCleared { get; set; }

    public bool ChildViewActive { get; set; }

    public bool ChildSessionsEnabled
    {
        get;
        set
        {
            field = value;
            lock (_gate)
            {
                _chrome.AgentsEnabled = value;
            }
        }
    } = true;

    internal Action<string>? OnChildShortcut { get; set; }

    public Action? OnSideCancelled { get; set; }

    internal bool SideQuestionOpen
    {
        get
        {
            lock (_gate)
            {
                return _sideOpen;
            }
        }
    }

    internal bool OverlayVisible
    {
        get
        {
            lock (_gate)
            {
                return BashPage is not null || _pursuePage is not null || _resumePicker is not null || _overlayWidget is not null || _modalOverlay.Count > 0;
            }
        }
    }

    public bool ShowEstimatedTokens
    {
        get
        {
            lock (_gate)
            {
                return _showEstimatedTokens;
            }
        }
        set
        {
            lock (_gate)
            {
                _showEstimatedTokens = value;
                RefreshTokenEstimateUnlocked();
                PaintUnlocked(force: true);
            }
        }
    }

    /// <summary>
    /// Redraws everything after the palette changed; cached transcript rows hold old colors.
    /// </summary>
    public void RepaintTheme()
    {
        lock (_gate)
        {
            _log.InvalidateCache();
            PaintUnlocked(force: true);
        }
    }

    public void SetTodoBar(bool visible, int rows)
    {
        lock (_gate)
        {
            _showTodoBar = visible;
            _todoBarRows = rows;
            PaintUnlocked(force: true);
        }
    }

    public bool VerboseTools
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseTools;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseTools = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseCommands
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseCommands;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseCommands = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseResults
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseResults;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseResults = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseCalls
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseCalls;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseCalls = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseApprovals
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseApprovals;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseApprovals = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseReview
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseReview;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseReview = value;
                PaintUnlocked(force: true);
            }
        }
    }

    public bool VerboseThinking
    {
        get
        {
            lock (_gate)
            {
                return _log.VerboseThinking;
            }
        }
        set
        {
            lock (_gate)
            {
                _log.VerboseThinking = value;
                PaintUnlocked(force: true);
            }
        }
    }

    internal string ChromeWorkspaceRoot
    {
        get
        {
            lock (_gate)
            {
                return _chrome.WorkspaceRoot;
            }
        }
    }

    internal string ChromeProgress
    {
        get
        {
            lock (_gate)
            {
                return _chrome.Progress;
            }
        }
    }

    internal string ChromeModel
    {
        get
        {
            lock (_gate)
            {
                return _chrome.Model;
            }
        }
    }

    public TokenUsage? LastUsage
    {
        get
        {
            lock (_gate)
            {
                return _lastUsage;
            }
        }
    }

    internal string ChromeUsage
    {
        get
        {
            lock (_gate)
            {
                return _chrome.Usage;
            }
        }
    }

    internal string ChromeUsageTotal
    {
        get
        {
            lock (_gate)
            {
                return _chrome.UsageTotal;
            }
        }
    }

    internal string ChromeContextWindow
    {
        get
        {
            lock (_gate)
            {
                return _chrome.ContextWindow;
            }
        }
    }

    internal string ChromeTokenEstimate
    {
        get
        {
            lock (_gate)
            {
                return _chrome.TokenEstimate;
            }
        }
    }

    public IDisposable Open()
    {
        lock (_gate)
        {
            _screen?.Dispose();
            _painter.Clear();
            _decoder.Reset();
            _screen = AlternateScreen.TryEnter();
            PaintUnlocked(force: true);
        }

        return this;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _screen?.Dispose();
            _screen = null;
            _painter.Clear();
            _decoder.Reset();
        }
    }

    public void SetSlashCommands(IReadOnlyList<SlashOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            _slashOptions.Clear();
            _slashOptions.AddRange(options);
            _picker = null;
        }
    }

    public void WriteHeader(
        string model,
        string workspaceRoot,
        bool planMode,
        ApprovalMode approval,
        string thinking = "",
        string promptSet = "",
        int contextWindow = 0,
        string serviceTier = "",
        string speed = "",
        string? customMode = null)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            _chrome.Model = model;
            _chrome.WorkspaceRoot = workspaceRoot;
            _chrome.PlanMode = planMode;
            _chrome.CustomMode = customMode;
            _composer.CustomMode = customMode;
            _chrome.Approval = ApprovalLabel.For(approval);
            _chrome.Thinking = thinking;
            _chrome.ServiceTier = serviceTier;
            _chrome.Speed = speed;
            _chrome.ContextWindow = UsageText.FormatWindow(contextWindow);
            ContextWindow = contextWindow;
            _chrome.PromptSet = promptSet;
            _composer.PlanMode = planMode;
            if (Framed)
            {
                PaintUnlocked(force: true);
                return;
            }

            var mode = MarkupText.Escape(ModeLabel.For(planMode, customMode));
            var modeColor = customMode is not null ? Theme.Custom : planMode ? Theme.Plan : Theme.Work;
            var thinkingText = string.IsNullOrWhiteSpace(thinking)
                ? string.Empty
                : $"  ·  {MarkupText.Escape(thinking)}";
            var promptText = string.IsNullOrWhiteSpace(promptSet)
                ? string.Empty
                : $"  ·  Prompt {MarkupText.Escape(_chrome.Name(promptSet))}";
            AnsiConsole.MarkupLine(
                $"[{Theme.Chrome}]{MarkupText.Escape(model)}  ·  [/]"
                + $"[{modeColor}]{mode}[/]"
                + $"[{Theme.Chrome}]  ·  {MarkupText.Escape(ApprovalLabel.For(approval))}"
                + $"{thinkingText}{promptText}  ·  "
                + $"{MarkupText.Escape(PathDisplay.Shorten(workspaceRoot))}[/]");
            AnsiConsole.WriteLine();
        }
    }

    /// <summary>
    /// Sets the label for settings that apply on the next turn.
    /// </summary>
    internal void SetPending(string pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        lock (_gate)
        {
            if (_chrome.Pending == pending)
            {
                return;
            }

            _chrome.Pending = pending;
            PaintUnlocked(force: false);
        }
    }

    /// <summary>
    /// Sets the provider name, session id, and topic the custom status line can show.
    /// </summary>
    internal void SetIdentity(string provider, string sessionId, string topic = "")
    {
        lock (_gate)
        {
            _chrome.Provider = provider;
            _chrome.SessionId = sessionId;
            _chrome.Topic = topic;
            PaintUnlocked(force: false);
        }
    }

    /// <summary>
    /// Projects main-session metrics and capabilities, even while a child has focus.
    /// </summary>
    internal void SetSessionDetails(SessionChrome chrome)
    {
        lock (_gate)
        {
            var metrics = chrome.Metrics;
            _chrome.Details = new SessionDetails
            {
                FirstToken = metrics.FirstTokenTicks is { } first ? TimeSpan.FromTicks(first) : null,
                RequestDuration = metrics.RequestTicks is { } round ? TimeSpan.FromTicks(round) : null,
                OutputRate = metrics.GetOutputRate(),
                AverageRate = metrics.GetAverageRate(),
                Retries = metrics.Retries,
                Compactions = metrics.Compactions,
                LastCompaction = metrics.LastCompactionUtc,
                CompactionDuration = metrics.LastCompactionTicks is { } compact ? TimeSpan.FromTicks(compact) : null,
                Succeeded = metrics.Succeeded,
                Failed = metrics.Failed,
                Rejected = metrics.Rejected,
                SuccessRate = metrics.GetSuccessRate(),
                Started = chrome.StartedUtc == default ? null : chrome.StartedUtc,
                ReportedReasoning = UsageText.FormatScoped(chrome.ReportedReasoningTokens, "Reasoning"),
                Turns = chrome.UserTurns,
                ModelCalls = chrome.ModelCalls,
                ToolCalls = chrome.ToolCalls,
                Approval = chrome.Reviewer?.Model,
                Extended = chrome.ExtendedApproval?.Reviewer.Model,
                Compaction = chrome.Compaction?.Model,
                Image = chrome.Image?.Model,
                Audio = chrome.Audio?.Model,
                Video = chrome.Video?.Model,
                Document = chrome.Document?.Model,
                Skills = chrome.SkillsEnabled,
                Plugins = chrome.PluginsEnabled ? chrome.Plugins : null,
                McpServers = chrome.McpEnabled ? chrome.McpServers : null,
                McpTools = chrome.McpEnabled ? chrome.McpTools : null,
                External = chrome.ExternalToolsEnabled ? chrome.ExternalTools : null,
                WorkTools = chrome.WorkTools,
                PlanTools = chrome.PlanTools,
                GlobalRules = chrome.GlobalRulesEnabled,
                ProjectRules = chrome.ProjectRulesEnabled
            };
            if (_chrome.CustomStatusLine)
            {
                PaintUnlocked(force: false);
            }
        }
    }

    internal void SetContextDiagnostics(SessionChrome chrome)
    {
        lock (_gate)
        {
            _chrome.EstimatorName = chrome.TokenEstimator ?? "";
            _chrome.EstimatorFallback = chrome.TokenEstimatorFallback;
            _chrome.EstimatorFallbackFrom = chrome.TokenEstimatorFallbackFrom ?? "";
            _chrome.EstimatorNextLaunch = chrome.TokenEstimatorNextLaunch ?? "";
            _chrome.CompactionLimit = chrome.CompactionLimit;
            UpdateCompactionHeadroomUnlocked();
            if (_chrome.CustomStatusLine)
            {
                PaintUnlocked(force: false);
            }
        }
    }

    internal void SetAttachmentUploads(AttachmentUploadsChanged? change)
    {
        lock (_gate)
        {
            _chrome.AttachmentUploadReuse = change is { Total: > 0 } ? (change.Reused, change.Total) : null;
            if (_chrome.CustomStatusLine)
            {
                PaintUnlocked(force: false);
            }
        }
    }

    internal void SetTurnBudget(TurnBudgetChanged change)
    {
        lock (_gate)
        {
            _chrome.ModelBudget = change.Model;
            _chrome.ToolBudget = change.Tool;
            if (_chrome.CustomStatusLine)
            {
                PaintUnlocked(force: false);
            }
        }
    }

    /// <summary>Sets the custom fields for enabled approval reviewers.</summary>
    internal void SetReviewers(ReviewerChrome? reviewer, ExtendedApprovalChrome? extended)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        AddReviewer(fields, "approval", "Reviewer", reviewer);
        if (extended is not null)
        {
            AddReviewer(fields, "extended", "Extended", extended.Reviewer);
            fields["extended-trigger"] = "Extended Trigger " + extended.Trigger;
            fields["extended-primary"] = "Extended Primary " + (extended.IncludePrimaryReview ? "On" : "Off");
        }

        lock (_gate)
        {
            _chrome.ReviewerFields = fields;
            PaintUnlocked(force: false);
        }
    }

    private static void AddReviewer(
        Dictionary<string, string> fields,
        string key,
        string label,
        ReviewerChrome? reviewer)
    {
        if (reviewer is null)
        {
            return;
        }

        fields[key + "-provider"] = label + " " + reviewer.Provider;
        fields[key + "-model"] = label + " " + reviewer.Model;
        AddSlot(fields, key + "-thinking", label, reviewer.Thinking);
        AddSlot(fields, key + "-tier", label, reviewer.ServiceTier);
        AddSlot(fields, key + "-speed", label, reviewer.Speed);
        AddSlot(fields, key + "-context", label, reviewer.Context);
    }

    private static void AddSlot(Dictionary<string, string> fields, string name, string label, string value)
    {
        if (value.Length > 0)
        {
            fields[name] = label + " " + value;
        }
    }

    public void SetChrome(
        bool planMode,
        ApprovalMode approval,
        string thinking = "",
        string? model = null,
        string? workspaceRoot = null,
        string? promptSet = null,
        int? contextWindow = null,
        string? serviceTier = null,
        string? speed = null,
        string? customMode = null)
    {
        lock (_gate)
        {
            _chrome.PlanMode = planMode;
            _composer.PlanMode = planMode;
            _chrome.CustomMode = customMode;
            _composer.CustomMode = customMode;
            _chrome.Approval = ApprovalLabel.For(approval);
            _chrome.Thinking = thinking;
            if (serviceTier is not null)
            {
                _chrome.ServiceTier = serviceTier;
            }

            if (speed is not null)
            {
                _chrome.Speed = speed;
            }

            if (contextWindow is int window)
            {
                _chrome.ContextWindow = UsageText.FormatWindow(window);
                ContextWindow = window;
            }

            if (promptSet is not null)
            {
                _chrome.PromptSet = promptSet;
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                _chrome.Model = model;
            }

            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                _chrome.WorkspaceRoot = workspaceRoot;
            }

            PaintUnlocked(force: true);
        }
    }

    private readonly StatusLineMenu _statusMenu = new();
    internal Action<StatusLineSettings>? SaveStatusLine { get; set; }
    internal Func<IReadOnlyList<string>>? StatusLineFields
    {
        set => _statusMenu.ListFields = value;
    }

    internal IReadOnlyList<PaintLine> PaintStatusLineMenu(int width, int height) =>
        _statusMenu.Paint(_menuRow, width, height);

    // Saving publishes preferences back through the engine. Release the renderer lock first.
    private void PersistStatusLine(StatusLineSettings line)
    {
        try
        {
            SaveStatusLine?.Invoke(line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            lock (_gate)
            {
                _statusMenu.Error = "Cannot save status line settings.";
                PaintUnlocked(force: true);
            }
        }
    }

    public void SetStatusLine(
        bool enabled,
        IReadOnlyList<string> fields,
        IReadOnlyList<StatusLineRule> rules,
        IReadOnlyList<string> dropOrder,
        bool titleCase)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(dropOrder);
        lock (_gate)
        {
            _statusMenu.Settings = new StatusLineSettings(enabled, fields, rules, dropOrder, titleCase);
            _chrome.CustomStatusLine = enabled;
            _chrome.StatusLineFields = [.. fields];
            _chrome.StatusLineRules = [.. rules.Select(rule => new StatusFieldRule(rule.Field, rule.Keep, rule.HideBelow))];
            _chrome.StatusLineDropOrder = [.. dropOrder];
            _chrome.NameFormat = titleCase ? DisplayCase.Token : static name => name;
            PaintUnlocked(force: true);
        }
    }

    public void SetApprovalColors(bool enabled)
    {
        lock (_gate)
        {
            _chrome.ApprovalColors = enabled;
            PaintUnlocked(force: true);
        }
    }

    public void SetPluginStatus(IReadOnlyList<StatusFieldValue> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        lock (_gate)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                if (field is null || string.IsNullOrWhiteSpace(field.Name))
                {
                    continue;
                }

                values[field.Name] = field.Text ?? string.Empty;
            }

            _chrome.PluginFields = values;
            _pluginStatusDirty = true;
        }
    }

    private static CacheDetails CacheFields(SessionCacheUsage? usage)
    {
        if (usage is null)
        {
            return new();
        }
        string Writes(int seconds) => UsageText.FormatScoped(
            usage.WritesByLifetime.FirstOrDefault(write => write.LifetimeSeconds == seconds)?.Tokens, "Write");
        return new(UsageText.FormatScoped(usage.InputTokens, "Input"), usage.GetMissRatePercent(),
            Writes(300), Writes(3600), $"{usage.RequestCount}", $"{usage.ComparableRequests}/{usage.RequestCount}");
    }

    private void ApplyRequestCacheUnlocked(SessionCacheUsage? request)
    {
        _chrome.RequestCacheHitRate = request?.GetReadRatePercent();
        _chrome.RequestCacheRead = UsageText.FormatScoped(request?.ReadTokens, "Cache Read");
        _chrome.RequestCacheWrite = UsageText.FormatScoped(request?.WriteTokens, "Cache Write");
        _chrome.RequestCacheMiss = UsageText.FormatScoped(request?.GetMissTokens(), "Cache Miss Tokens");
    }

    internal void SetCacheUsage(SessionCacheUsage? usage, SessionCacheUsage? request)
    {
        lock (_gate)
        {
            ApplyRequestCacheUnlocked(request);
            _chrome.LastCache = CacheFields(request);
            _chrome.TotalCache = CacheFields(usage);
            _chrome.SessionCacheHitRate = usage?.GetReadRatePercent();
            _chrome.SessionCacheInput = UsageText.FormatScoped(usage?.InputTokens, "Cache Input");
            _chrome.SessionCacheRead = UsageText.FormatScoped(usage?.ReadTokens, "Cache Read");
            _chrome.SessionCacheWrite = UsageText.FormatScoped(usage?.WriteTokens, "Cache Write");
            _chrome.SessionCacheMiss = UsageText.FormatScoped(usage?.GetMissTokens(), "Cache Miss Tokens");
            _chrome.SessionCacheMissRate = usage?.GetMissRatePercent();
            if (_chrome.CustomStatusLine || _log.Layout is { TodoSidebar: true })
            {
                PaintUnlocked(force: true);
            }
        }
    }

    public void WriteUser(string text) => WriteUser(ComposerDraft.Literal(text));

    internal void WriteUser(ComposerDraft draft)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            AddUserUnlocked(draft);
            PaintUnlocked(force: true);
        }
    }

    private void AddUserUnlocked(ComposerDraft draft)
    {
        _log.AddUser(draft);
        if (!Framed)
        {
            var labels = string.Join(' ', draft.Attachments.Select(a => a.Label));
            var text = labels.Length == 0 ? draft.Text : string.IsNullOrWhiteSpace(draft.Text) ? labels : $"{draft.Text}\n\n{labels}";
            WriteFallback(TranscriptKind.User, text);
        }
    }

    internal void WriteChildNotes(IReadOnlyList<string> notes)
    {
        if (notes.Count == 0)
        {
            return;
        }

        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.AddChildNotes(notes);
            PaintUnlocked(force: true);
        }
    }

    public void WriteNote(string text)
    {
        Add(TranscriptKind.Note, text);
    }

    public void WriteSummary(string text)
    {
        Add(TranscriptKind.Summary, text);
    }

    internal void WriteReport(string title, IRenderable widget, string fallbackText)
    {
        ArgumentNullException.ThrowIfNull(widget);
        ArgumentNullException.ThrowIfNull(fallbackText);
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.Add(TranscriptKind.Note, fallbackText, widget, reportTitle: title);
            if (!Framed)
            {
                AnsiConsole.Write(widget);
                AnsiConsole.WriteLine();
            }

            PaintUnlocked(force: true);
        }
    }

    public void WriteError(string text)
    {
        Add(TranscriptKind.Error, text);
    }

    public void WriteApprovalPass(IRenderable card, bool review = false, string? callId = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.Add(TranscriptKind.Approval, string.Empty, card, review: review, callId: callId);
            if (!Framed && ShowsApprovalUnlocked(review))
            {
                AnsiConsole.Write(card);
                AnsiConsole.WriteLine();
            }

            PaintUnlocked(force: true);
        }
    }

    public void WriteHelp(IReadOnlyList<SlashCompletion>? extras = null)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            AddHelpUnlocked(
                "F2           Expand, cycle or fold foreground Bash output",
                "F3           Transcript content visibility",
                "Ctrl+B       Background Bash tasks and logs",
                "F7           Inspect child sessions; Esc returns to parent",
                "F8           Full-screen editor; F8 or Ctrl+S applies, Esc cancels",
                "Enter        Submit; queue while working",
                "Empty Enter  Send the queue now",
                "Queue        Stays above the composer; sends after this tool or turn",
                "Ctrl+J       Newline",
                "\\ Enter      Newline",
                "Tab          Cycle modes, or complete / and arguments",
                "Shift+Tab    Cycle modes backward",
                "?            Shortcuts when empty",
                "Ctrl+O       Toggle verbose tool results",
                "Ctrl+G       Toggle verbose command output",
                "PageUp       Scroll transcript (also PageDown and wheel)",
                "Up/Down      Move cursor; at edge, browse prompt history",
                "Shift+Drag   Select terminal text (Option or Fn on some macOS terminals)");
            foreach (var spec in SlashCatalog.BuiltIn)
            {
                var names = "/" + spec.Name;
                if (spec.Aliases.Count > 0)
                {
                    names += "  " + string.Join("  ", spec.Aliases.Select(alias => "/" + alias));
                }

                AddHelpUnlocked($"{names,-28}{spec.Help}");
            }

            AddHelpUnlocked("Up          Focus attachments from the first text row. Left/Right select, Delete removes.");
            AddHelpUnlocked("Ctrl+C      Return the message before output; otherwise stop. Idle clears, twice exits");
            if (extras is not null)
            {
                foreach (var command in extras)
                {
                    var help = string.IsNullOrWhiteSpace(command.Help)
                        ? command.Name
                        : command.Help;
                    AddHelpUnlocked($"/{command.Name,-27}{help}");
                }
            }

            PaintUnlocked(force: true);
        }
    }

    internal void WriteStatus(SessionStatus status, bool full)
    {
        ArgumentNullException.ThrowIfNull(status);
        lock (_gate)
        {
            CommitLiveUnlocked();
            _chrome.WorkspaceRoot = status.WorkspaceRoot;
            _chrome.PlanMode = status.PlanMode;
            _chrome.CustomMode = status.Mode;
            _composer.CustomMode = status.Mode;
            _chrome.Approval = ApprovalLabel.For(status.Approval);
            _chrome.Thinking = status.Thinking;
            _chrome.ContextWindow = UsageText.FormatWindow(status.ContextWindow);
            ContextWindow = status.ContextWindow;
            _chrome.PromptSet = status.PromptSet == PromptSetNames.Default
                ? string.Empty
                : status.PromptSet;
            ApplyUsageUnlocked(status.Usage, status.CumulativeUsage, status.ContextWindow);
            var text = StatusText.Format(status, full);
            var widget = StatusWidget.Create(status, full);
            _log.Add(TranscriptKind.Note, text, widget, reportTitle: full ? "/status full" : "/status");
            if (!Framed)
            {
                AnsiConsole.Write(widget);
                AnsiConsole.WriteLine();
            }
            PaintUnlocked(force: true);
        }
    }

    internal void ShowStatsPage(IRenderable page)
    {
        ArgumentNullException.ThrowIfNull(page);
        lock (_gate)
        {
            CommitLiveUnlocked();
            BashPage = null;
            _pursuePage = null;
            _fullPageOverlay = true;
            _pageScroll = 0;
            _modalOverlay.Clear();
            _overlayWidget = page;
            PaintUnlocked(force: true);
        }
    }

    internal void ShowSideQuestion(SideQuestionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            _side = snapshot;
            if (SideQuestionWidget.IsEmpty(snapshot))
            {
                _sideOpen = false;
                _sideSuspended = false;
                _sideIndex = 0;
                _sideScroll = 0;
                PaintUnlocked(force: true);
                return;
            }

            if (_composerPaused)
            {
                if (snapshot.Announce)
                {
                    _sideSuspended = true;
                }

                return;
            }

            if (_fullPageOverlay)
            {
                return;
            }

            if (snapshot.Announce || _sideOpen)
            {
                if (snapshot.Announce)
                {
                    _sideIndex = SideQuestionWidget.LatestSlot(snapshot);
                    _sideScroll = 0;
                    _sideStick = true;
                }
                else
                {
                    var last = Math.Max(0, SideQuestionWidget.SlotCount(snapshot) - 1);
                    _sideIndex = Math.Clamp(_sideIndex, 0, last);
                }

                _sideOpen = true;
            }

            PaintUnlocked(force: true);
        }
    }

    internal void DismissSideQuestion()
    {
        lock (_gate)
        {
            if (!_sideOpen)
            {
                return;
            }

            _sideOpen = false;
            PaintUnlocked(force: true);
        }
    }

    public void WriteTurnFooter(
        TurnResult result,
        TokenUsage? usage,
        TokenUsage? cumulativeUsage,
        int contextWindow)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.SetActive(false);
            ApplyUsageUnlocked(
                usage ?? result.Usage,
                cumulativeUsage,
                contextWindow);
            ClearRetryUnlocked();
            _chrome.ToolCount = result.ToolCallCount;
            _chrome.Elapsed = _turnStarted is null
                ? string.Empty
                : UsageText.FormatElapsed(EventTime - _turnStarted.Value);
            _chrome.Activity = string.Empty;
            _chrome.Progress = string.Empty;
            _chrome.RequestStarted = null;
            _chrome.ActiveTools = "";
            _chrome.TokenEstimate = "";
            _chrome.StatusTokenEstimate = "";
            var suppressInterrupted = _suppressInterruptedNote
                && result.StopReason == TurnStopReason.Interrupted;
            _suppressInterruptedNote = false;
            if (result.StopReason != TurnStopReason.Completed && !suppressInterrupted)
            {
                var stopReason = DisplayCase.Token(result.StopReason.Value);
                _log.Add(TranscriptKind.Note, stopReason);
                WriteFallback(TranscriptKind.Note, stopReason);
            }

            PaintUnlocked(force: true);
        }
    }

    public void ClearConversation()
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.Clear();
            _selectedMessage = null;
            ClearRange();
            _copyNotice = null;
            _focus = null;
            _browsing = false;
            _scrollBack = 0;
            _scrollAnchor.Reset();
            PaintUnlocked(force: true);
        }
    }

    internal void RebuildView(Action replay)
    {
        lock (_gate)
        {
            _rebuildingView = true;
            try
            {
                ResetView();
                replay();
            }
            finally
            {
                ReplayTime = null;
                _rebuildingView = false;
            }
            PaintUnlocked(force: true);
        }
    }

    internal void ResetView()
    {
        lock (_gate)
        {
            ClearConversation();
            ClearRetryUnlocked();
            _turnStarted = null;
            _toolNames.Clear();
            _toolCallNames.Clear();
            _chrome.RequestStarted = null;
            _chrome.ActiveTools = "";
            _sidebarPage = 0;
            _todoItems.Clear();
            _chrome.TodoProgress = null;
            _streamedTokens = 0;
            _chrome.Activity = string.Empty;
            _chrome.Progress = string.Empty;
            _chrome.Elapsed = string.Empty;
            _chrome.TokenEstimate = string.Empty;
            _chrome.StatusTokenEstimate = string.Empty;
            _chrome.ToolCount = 0;
            ApplyUsageUnlocked(null, null, ContextWindow);
        }
    }

    public void SeedPromptHistory(IEnumerable<string> entries)
    {
        lock (_gate)
        {
            _composer.SeedHistory(entries);
        }
    }

    public void ForgetAttachments()
    {
        lock (_gate)
        {
            _composer.ForgetAttachments();
            _editor?.ForgetAttachments();
        }
    }

    public void WriteHistory(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.Clear();
            _selectedMessage = null;
            ClearRange();
            _copyNotice = null;
            _focus = null;
            _browsing = false;
            _scrollBack = 0;
            _scrollAnchor.Reset();
            foreach (var line in TranscriptReplay.Lines(items))
            {
                if (line.UserDraft is { } draft)
                {
                    AddUserUnlocked(draft);
                    continue;
                }
                _log.Add(line.Kind, line.Text, toolName: line.ToolName, callId: line.CallId);
                WriteFallback(line.Kind, line.Text, line.ToolName);
            }
            _log.FinishFade();

            PaintUnlocked(force: true);
        }
    }

    public void BeginTurn()
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            _log.SetActive(true);
            _turnStarted = EventTime;
            _chrome.RequestStarted = _turnStarted;
            _chrome.ActiveTools = "";
            _toolNames.Clear();
            _toolCallNames.Clear();
            _streamedTokens = 0;
            SetTurnActivityUnlocked("Running", ProgressText.WaitingForModel);
            _chrome.ToolCount = 0;
            _chrome.Elapsed = string.Empty;
            PaintUnlocked(force: true);
        }
    }

    public void OnStreamEvent(ChatStreamEvent streamEvent, int? estimatedTokens = null)
    {
        lock (_gate)
        {
            switch (streamEvent)
            {
                case ChatReasoningTextDelta reasoning when reasoning.Text.Length > 0:
                    OpenLiveUnlocked(TranscriptKind.Thinking);
                    var reasoningText = _log.AppendLive(TranscriptKind.Thinking, _reasoningText.Next(reasoning));
                    _streamedTokens = estimatedTokens ?? 0;
                    SetTurnActivityUnlocked("Thinking", ProgressText.Thinking);
                    if (_log.VerboseThinking && reasoningText.Length > 0)
                    {
                        WriteFallbackDelta(TranscriptKind.Thinking, reasoningText);
                    }
                    PaintUnlocked(force: false);
                    break;
                case ChatTextDelta text when text.Text.Length > 0:
                    OpenLiveUnlocked(TranscriptKind.Assistant);
                    var assistantText = _log.AppendLive(TranscriptKind.Assistant, text.Text);
                    _streamedTokens = estimatedTokens ?? 0;
                    SetTurnActivityUnlocked("Writing", ProgressText.Writing);
                    if (assistantText.Length > 0)
                    {
                        WriteFallbackDelta(TranscriptKind.Assistant, assistantText);
                    }
                    PaintUnlocked(force: false);
                    break;
                case ChatToolCallDelta toolCall:
                    if (toolCall.NameDelta.Length > 0)
                    {
                        var name = _toolNames.Apply(
                            toolCall.CandidateIndex,
                            toolCall.ItemIndex,
                            toolCall.NameDelta);
                        SetTurnActivityUnlocked(
                            DisplayCase.Token(name),
                            ProgressText.Calling(name));
                    }

                    PaintUnlocked(force: false);
                    break;
                default:
                    break;
            }
        }
    }

    public void OnRetry(SessionRetryAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        lock (_gate)
        {
            DiscardLiveUnlocked();
            _streamedTokens = 0;
            _retryUntil = EventTime + attempt.Delay;
            _retryAttempt = attempt.Attempt;
            SetTurnActivityUnlocked("Retrying", ProgressText.Retrying(attempt.Attempt, attempt.Delay));
            var note = "Retrying model request  " + attempt.Message;
            _log.Add(TranscriptKind.Note, note);
            WriteFallback(TranscriptKind.Note, note);
            PaintUnlocked(force: true);
        }
    }

    public void OnModelRoundClosed()
    {
        lock (_gate)
        {
            _streamedTokens = 0;
            RefreshTokenEstimateUnlocked();
            _chrome.RequestStarted = null;
            CommitLiveUnlocked();
            PaintUnlocked(force: true);
        }
    }

    public void OnToolCalls(IReadOnlyList<ToolCall> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        lock (_gate)
        {
            CommitLiveUnlocked();
            foreach (var call in calls)
            {
                var text = ToolCallText.Summary(call.Name, call.Arguments);
                _toolCallNames[call.CallId] = call.Name;
                _log.Add(TranscriptKind.Tool, text, toolName: call.Name, callId: call.CallId);
                WriteFallback(TranscriptKind.Tool, text);
            }

            if (calls.Count > 0)
            {
                _chrome.RequestStarted = null;
                _chrome.ActiveTools = string.Join(", ", _toolCallNames.Values.Distinct());
                SetTurnActivityUnlocked(
                    DisplayCase.Token(calls[0].Name),
                    ProgressText.Running(calls[0].Name));
                PaintUnlocked(force: true);
            }
        }
    }

    public void OnToolResults(IReadOnlyList<ToolResult> results)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            foreach (var result in results)
            {
                var body = ToolResultText.Body(ComposerContent.Display(SessionContent.FromToolResult(result)));
                var kind = result.Status == ToolResultStatus.Success
                    ? TranscriptKind.Result
                    : TranscriptKind.Error;
                var toolName = _toolCallNames.TryGetValue(result.CallId, out var name)
                    ? name
                    : null;
                _toolCallNames.Remove(result.CallId);
                _log.Add(kind, body, toolName: toolName, callId: result.CallId);
                WriteFallback(kind, body, toolName);
            }

            _chrome.ActiveTools = string.Join(", ", _toolCallNames.Values.Distinct());
            _chrome.RequestStarted = _toolCallNames.Count == 0 ? EventTime : null;
            _chrome.ToolCount += results.Count;
            _streamedTokens = 0;
            SetTurnActivityUnlocked("Running", ProgressText.WaitingForModel);
            PaintUnlocked(force: true);
        }
    }

    private IEnumerable<SidebarSection> SidebarSections()
    {
        static string Token(string value) => DisplayCase.Token(value.Replace('-', ' '));

        if (_log.Layout?.SidebarDetail == "Agents")
        {
            foreach (var child in _childSessions)
            {
                yield return new("Agent " + child.Id[..Math.Min(8, child.Id.Length)],
                    ("Agent", Token(child.Agent)), ("Status", Token(child.Status)), ("Task", child.Label),
                    ("Calls", $"{child.ModelCalls} model, {child.ToolCalls} tools"), ("Reason", Token(child.StopReason ?? "")));
            }
        }
        else if (_pursue is { } state)
        {
            yield return new("Pursue", ("Status", Token(PursueState.StatusToken(state.Status))),
                ("Phase", state.Phase == PursuePhase.None ? "" : PursueState.PhaseToken(state.Phase)),
                ("Checks", $"{state.Checks}"), ("Continues", $"{state.Continuations}"),
                ("Stalls", $"{state.Stalls}"), ("Objective", state.Objective),
                ("Reason", state.Reason), ("Next", state.NextStep));
        }
    }

    internal void SetChildSessions(IReadOnlyList<CrystalCode.Engine.Home.ChildSessionDocument> children, string? focus,
        bool repaint = true)
    {
        lock (_gate)
        {
            ChildViewActive = focus is not null;
            ChildFocus = focus;
            _childSessions = children.ToArray();
            _childRows = [];
            _chrome.AgentsCompleted = children.Count(static child => child.Status == TurnStopReason.Completed.Value);
            _chrome.AgentsRunning = children.Count(static child => child.Status == "running");
            _chrome.AgentsQueued = children.Count(static child => child.Status == "queued");
            if (repaint)
            {
                PaintUnlocked(force: true);
            }
        }
    }

    internal void ShowContextEstimate(int tokens)
    {
        lock (_gate)
        {
            var percent = ContextWindow > 0 ? Math.Clamp((double)tokens / ContextWindow * 100, 0, 100) : 0;
            var suffix = _chrome.Usage.IndexOf("  ·  ", StringComparison.Ordinal);
            var totals = suffix < 0 ? string.Empty : _chrome.Usage[suffix..];
            _chrome.RemainingTokens = ContextWindow > 0 ? $"~{Math.Max(0, ContextWindow - tokens)}" : "";
            _chrome.ContextFraction = ContextWindow > 0 ? percent / 100 : null;
            _chrome.ContextUsed = FormattableString.Invariant($"CTX ~{percent:0.0}%");
            _chrome.ContextLeft = FormattableString.Invariant($"CTX ~{100 - percent:0.0}% Left");
            _chrome.ContextTokens = $"~{tokens} / {ContextWindow} CTX";
            _chrome.Usage = _chrome.ContextUsed + totals;
            _statusContext = (tokens, true);
            UpdateCompactionHeadroomUnlocked();
            PaintUnlocked(force: false);
        }
    }

    public void ShowUsage(TokenUsage? usage, TokenUsage? cumulativeUsage)
    {
        lock (_gate)
        {
            ApplyUsageUnlocked(usage, cumulativeUsage, ContextWindow);
            PaintUnlocked(force: true);
        }
    }

    public void ShowUsage(TokenUsage? usage)
    {
        ShowUsage(usage, usage);
    }

    /// <summary>
    /// Applies usage that arrives while a turn streams. Painting is throttled.
    /// </summary>
    internal void ShowLiveUsage(TokenUsage? usage, TokenUsage? cumulativeUsage)
    {
        lock (_gate)
        {
            ApplyUsageUnlocked(usage, cumulativeUsage, ContextWindow);
            PaintUnlocked(force: false);
        }
    }

    public void CloseStream()
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            PaintUnlocked(force: true);
        }
    }

    public void SetOverlay(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        lock (_gate)
        {
            _quickPicker = null;
            _fullPageOverlay = false;
            _pageScroll = 0;
            _sideOpen = false;
            _overlayWidget = null;
            _modalOverlay.Clear();
            _modalOverlay.AddRange(lines);
            PaintUnlocked(force: true);
        }
    }

    public void SetOverlay(IRenderable widget)
    {
        ArgumentNullException.ThrowIfNull(widget);
        lock (_gate)
        {
            _quickPicker = null;
            _fullPageOverlay = false;
            _pageScroll = 0;
            _sideOpen = false;
            _modalOverlay.Clear();
            _overlayWidget = widget;
            PaintUnlocked(force: true);
        }
    }

    public void ClearOverlay()
    {
        lock (_gate)
        {
            CloseFullPageUnlocked();
            PaintUnlocked(force: true);
        }
    }

    public void SetProgress(string progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_gate)
        {
            if (!IsRetryCaption(progress))
            {
                ClearRetryUnlocked();
            }

            if (progress.Length == 0)
            {
                _chrome.RequestStarted = null;
                _chrome.ActiveTools = "";
            }
            else if (progress == ProgressText.WaitingForModel)
            {
                _chrome.RequestStarted ??= EventTime;
            }
            _chrome.Progress = progress;
            PaintUnlocked(force: true);
        }
    }

    public async Task PumpUntilAsync(
        Task wake,
        Func<SessionContent, CancellationToken, Task>? onSubmit,
        bool planMode,
        Func<bool, bool> cycleMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wake);
        ArgumentNullException.ThrowIfNull(cycleMode);
        lock (_gate)
        {
            _composer.PlanMode = planMode;
            _chrome.PlanMode = planMode;
            RefreshPickerUnlocked();
            PaintUnlocked(force: true);
        }

        while (!wake.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var burst = await ReadAvailableKeysAsync(
                wake,
                ignorePause: false,
                cancellationToken);
            if (burst is null)
            {
                break;
            }

            var submitted = await DispatchBurstAsync(burst, cycleMode, cancellationToken);

            if (submitted is not null)
            {
                if (_quickSubmission && QueueQuickPromptAsync is not null)
                {
                    await QueueQuickPromptAsync(submitted.Text, cancellationToken);
                }
                else if (onSubmit is not null)
                {
                    await onSubmit(submitted, cancellationToken);
                }
            }
        }

        await wake;
    }

    /// <summary>
    /// Shows the startup page, then runs <paramref name="start"/> until it
    /// completes. The page is up before the work starts, so no loading row is
    /// missed. Keys are read and discarded so nothing typed during startup
    /// reaches the composer. Ctrl+C calls <paramref name="cancel"/>; the page
    /// stays up until the work unwinds. A question opened during startup
    /// pauses the composer, so its own reader gets the keys and the session
    /// frame shows.
    /// </summary>
    internal async Task PumpStartupAsync(Func<Task> start, Action cancel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(cancel);
        lock (_gate)
        {
            _startupPage = true;
            _startupItems.Clear();
            _startupFrame = 0;
            _startupSpinnerAt = DateTimeOffset.UtcNow;
            PaintUnlocked(force: true);
        }

        Task wake;
        try
        {
            wake = start();
        }
        catch (Exception)
        {
            CloseStartupPage();
            throw;
        }

        try
        {
            while (!wake.IsCompleted)
            {
                var burst = await ReadAvailableKeysAsync(
                    wake,
                    ignorePause: false,
                    cancellationToken);
                if (burst is null)
                {
                    break;
                }

                if (burst.Any(IsInterruptKey))
                {
                    cancel();
                }

                lock (_gate)
                {
                    // The keys are dropped. Push would keep an unfinished
                    // escape sequence and attach it to the next real key.
                    _decoder.Reset();
                }
            }
        }
        catch (OperationCanceledException) when (!wake.IsCompleted)
        {
            // The same cancellation reaches the work, which is awaited below.
        }
        finally
        {
            CloseStartupPage();
        }

        await wake;
    }

    private void CloseStartupPage()
    {
        lock (_gate)
        {
            _startupPage = false;
            _startupItems.Clear();
            PaintUnlocked(force: true);
        }
    }

    internal static bool IsInterruptKey(ConsoleKeyInfo key) =>
        key.KeyChar == '\u0003'
        || (key.Key == ConsoleKey.C
            && key.Modifiers.HasFlag(ConsoleModifiers.Control)
            && !key.Modifiers.HasFlag(ConsoleModifiers.Alt)
            && !key.Modifiers.HasFlag(ConsoleModifiers.Shift));

    public void PauseComposer()
    {
        lock (_gate)
        {
            _quickPicker = null;
            if (!_composerPaused)
            {
                _sideSuspended = _sideOpen;
            }

            _composerPaused = true;
            _sideOpen = false;
        }
    }

    public void ResumeComposer()
    {
        lock (_gate)
        {
            _composerPaused = false;
            if (_sideSuspended
                && _side is not null
                && !SideQuestionWidget.IsEmpty(_side)
                && !_fullPageOverlay
                && BashPage is null && _pursuePage is null)
            {
                _sideOpen = true;
            }

            _sideSuspended = false;
            PaintUnlocked(force: true);
        }
    }

    public void SetQueue(IReadOnlyList<SessionContent> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_gate)
        {
            _queueItems.Clear();
            _queueItems.AddRange(items.Select(ComposerContent.ToDraft));
            _chrome.Queued = _queueItems.Count;
            PaintUnlocked(force: true);
        }
    }

    public void SetTodos(IReadOnlyList<TodoBarItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_gate)
        {
            _todoItems.Clear();
            _todoItems.AddRange(items);
            _chrome.TodoProgress = items.Count > 0 ? (items.Count(item => item.Mark == "x"), items.Count) : null;
            PaintUnlocked(force: true);
        }
    }

    /// <summary>
    /// True when Ctrl+C can put a recalled message into the composer without
    /// covering a draft, picker, or dialog.
    /// </summary>
    public bool CanRecallIntoComposer
    {
        get
        {
            lock (_gate)
            {
                return _composer.IsEmpty
                    && BashPage is null && _pursuePage is null
                    && _quickPicker is null
                    && _editor is null
                    && !_fullPageOverlay
                    && _overlayWidget is null
                    && _modalOverlay.Count == 0
                    && !_sideOpen;
            }
        }
    }

    /// <summary>
    /// Removes the recalled user line, including when notes or errors follow
    /// it, and puts that submitted text back. Text typed into the composer
    /// while the turn was stopping is kept after the recalled message.
    /// </summary>
    public void RestoreRecalledMessage(SessionContent content, bool restoreComposer = true)
    {
        ArgumentNullException.ThrowIfNull(content);
        lock (_gate)
        {
            _log.RemoveUserBeforeNotes(ComposerContent.SentText(content));
            _suppressInterruptedNote = true;
            if (restoreComposer)
            {
                RestoreDraftUnlocked(content);
            }

            PaintUnlocked(force: true);
        }
    }

    public void RestoreDraft(SessionContent content)
    {
        lock (_gate)
        {
            RestoreDraftUnlocked(content);
            PaintUnlocked(force: true);
        }
    }

    private void RestoreDraftUnlocked(SessionContent content)
    {
        var draft = _composer.IsEmpty ? content
            : new SessionContent([.. content.Parts, new SessionTextPart("\n\n"), .. ComposerContent.ToSession(_composer.Draft).Parts]);
        _composer.Replace(ComposerContent.ToDraft(draft));
        ComposerEdited();
        RefreshPickerUnlocked();
    }

    public void InsertAttachment(SessionAttachmentPart attachment)
    {
        lock (_gate)
        {
            _composer.InsertAttachment(ResourceKinds.Title(attachment.Kind), attachment.Number);
            ComposerEdited();
            RefreshPickerUnlocked();
            PaintUnlocked(force: true);
        }
    }

    private void ComposerEdited() => OnComposerEdited?.Invoke(ComposerContent.ToSession(_composer.Draft));

    public void SeedComposer(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        lock (_gate)
        {
            _composer.Insert(text);
            RefreshPickerUnlocked();
            PaintUnlocked(force: true);
        }
    }

    public bool TryClearComposer()
    {
        lock (_gate)
        {
            if (CloseInspector())
            {
                return true;
            }

            if (_quickPicker is not null)
            {
                _quickPicker = null;
                PaintUnlocked(force: true);
                return true;
            }
            if (_editor is not null)
            {
                _editor = null;
                ComposerEdited();
                PaintUnlocked(force: true);
                return true;
            }

            if (_fullPageOverlay)
            {
                CloseFullPageUnlocked();
                PaintUnlocked(force: true);
                return true;
            }

            if (_composer.IsEmpty)
            {
                return false;
            }

            _composer.Clear();
            ComposerEdited();
            _picker = null;
            PaintUnlocked(force: true);
            return true;
        }
    }

    public async Task<PromptRead> ReadPromptAsync(
        bool planMode,
        Func<bool, bool> cycleMode,
        Task? wake,
        bool preserveStream,
        bool ignorePause,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!preserveStream)
            {
                CommitLiveUnlocked();
            }

            _composer.PlanMode = planMode;
            _chrome.PlanMode = planMode;
            RefreshPickerUnlocked();
            PaintUnlocked(force: true);
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var burst = await ReadAvailableKeysAsync(
                wake,
                ignorePause,
                cancellationToken);
            if (burst is null)
            {
                return PromptRead.Ended;
            }

            var submitted = await DispatchBurstAsync(burst, cycleMode, cancellationToken);

            if (submitted is not null)
            {
                return new PromptRead(submitted, TurnEnded: false) { IsQuickPrompt = _quickSubmission };
            }
        }
    }

    internal async Task<SessionContent?> DispatchBurstAsync(
        IReadOnlyList<ConsoleKeyInfo> burst,
        Func<bool, bool> cycleMode,
        CancellationToken cancellationToken,
        bool checkSize = true)
    {
        IReadOnlyList<IInputEvent> events;
        lock (_gate)
        {
            _quickSubmission = false;
            events = _decoder.Push(burst);
        }

        var index = 0;
        while (index < events.Count)
        {
            SessionContent? submitted;
            string? copy;
            StatusLineSettings? statusLine;
            (VerboseTarget Target, bool Enabled)? visibility;
            bool pasteAttachment;
            bool clearSide;
            bool cancelSide;
            BashTaskPage? page;
            string? stopId;
            lock (_gate)
            {
                // Motion cannot page or edit the composer. Measure the screen once per burst.
                var motionOnly = events.All(item => item is InputPointer { Right: false, Released: false });
                if (motionOnly && checkSize && BelowUsableSize(out _, out _))
                {
                    return null;
                }
                var pageRows = motionOnly ? 0 : Math.Max(1, CurrentRegions().TranscriptRows - 1);
                submitted = null;
                pasteAttachment = false;
                clearSide = false;
                cancelSide = false;
                while (index < events.Count)
                {
                    submitted = DispatchUnlocked(events[index], pageRows, cycleMode, checkSize && !motionOnly);
                    index++;
                    pasteAttachment = _attachmentPasteRequested;
                    _attachmentPasteRequested = false;
                    clearSide = _sideClearRequested;
                    _sideClearRequested = false;
                    cancelSide = _sideCancelRequested;
                    _sideCancelRequested = false;
                    if (submitted is not null || pasteAttachment || clearSide || cancelSide || _quickOpenRequested
                        || BashPage?.StopId is not null || BashPage?.Copy is not null
                        || _pendingCopy is not null || _pendingVisibility is not null || _statusMenu.Pending is not null)
                    {
                        break;
                    }
                }

                statusLine = _statusMenu.Pending;
                _statusMenu.Pending = null;
                visibility = _pendingVisibility;
                _pendingVisibility = null;
                page = BashPage;
                stopId = page?.StopId;
                copy = page?.Copy ?? _pendingCopy;
                if (page is not null)
                {
                    page.Copy = null;
                    page.StopId = null;
                }
                _pendingCopy = null;
                if (!motionOnly)
                {
                    RefreshPickerUnlocked();
                }
                PaintUnlocked(force: true);
            }

            if (statusLine is not null)
            {
                PersistStatusLine(statusLine);
            }

            if (visibility is { } change)
            {
                PersistVisibility(change.Target, change.Enabled);
            }

            if (stopId is not null && page is not null)
            {
                var stopped = StopBashAsync is not null && await StopBashAsync(stopId, cancellationToken);
                lock (_gate)
                {
                    page.Notice = stopped ? "Stop requested." : "Task is no longer active.";
                    page.Refresh();
                    PaintUnlocked(force: true);
                }
            }

            if (copy is not null)
            {
                var copied = await CopyTextAsync(copy, cancellationToken);
                lock (_gate)
                {
                    if (page is null)
                    {
                        CopyNotice(copied ? "Markdown copied." : "Clipboard unavailable. Could not copy Markdown.");
                    }
                    else
                    {
                        page.Notice = copied ? "Log copied." : "Clipboard unavailable.";
                    }
                    PaintUnlocked(force: true);
                }
            }

            if (_quickOpenRequested)
            {
                _quickOpenRequested = false;
                if (LoadQuickPromptsAsync is not null)
                {
                    var catalog = await LoadQuickPromptsAsync(cancellationToken);
                    lock (_gate)
                    {
                        if (!_composerPaused && !_fullPageOverlay && !_sideOpen
                            && _overlayWidget is null && _modalOverlay.Count == 0)
                        {
                            _quickPicker = new QuickPromptPicker(catalog.Entries.Select(entry =>
                                new QuickPromptOption(entry.Name, entry.Text, entry.Error)).ToArray(),
                                catalog.Directory, catalog.Error);
                            PaintUnlocked(force: true);
                        }
                    }
                }
            }

            if (clearSide)
            {
                OnSideCleared?.Invoke();
            }

            if (cancelSide)
            {
                OnSideCancelled?.Invoke();
            }

            if (pasteAttachment && PasteAttachmentsAsync is not null)
            {
                var attachments = await PasteAttachmentsAsync(cancellationToken);
                if (attachments.Count > 0)
                {
                    lock (_gate)
                    {
                        foreach (var attachment in attachments)
                        {
                            var kind = ResourceKinds.Title(attachment.Kind);
                            if (_editor is { } editor)
                            {
                                editor.InsertAttachment(kind, attachment.Number);
                            }
                            else
                            {
                                _composer.InsertAttachment(kind, attachment.Number);
                            }
                        }

                        if (_editor is null)
                        {
                            ComposerEdited();
                            RefreshPickerUnlocked();
                        }

                        PaintUnlocked(force: true);
                    }
                }
            }

            if (submitted is not null)
            {
                return submitted;
            }
        }

        return null;
    }

    public Task<InputKey> ReadKeyAsync(CancellationToken cancellationToken) =>
        ReadKeyAsync(scrollPlainArrows: true, cancellationToken);

    internal Task<InputKey> ReadKeyAsync(bool scrollPlainArrows, CancellationToken cancellationToken) =>
        ReadKeyAsync(scrollPlainArrows, null, cancellationToken);

    internal async Task<InputKey> ReadKeyAsync(
        bool scrollPlainArrows,
        Action? refresh,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var burst = await ReadAvailableKeysAsync(
                wake: null,
                ignorePause: true,
                refresh,
                cancellationToken);
            if (burst is null)
            {
                continue;
            }

            InputKey? mapped = null;
            lock (_gate)
            {
                var pageRows = ScrollPageRows();
                var dirty = false;
                foreach (var item in _decoder.Push(burst))
                {
                    switch (item)
                    {
                        case InputPaste:
                            dirty = true;
                            break;
                        case InputWheel wheel:
                            ApplyScrollUnlocked(wheel.Delta);
                            dirty = true;
                            break;
                        case InputKey key:
                            if (TryReadKeyScroll(
                                key,
                                scrollPlainArrows,
                                pageRows,
                                out var delta))
                            {
                                ApplyScrollUnlocked(delta);
                                dirty = true;
                                break;
                            }

                            mapped = key;
                            break;
                        default:
                            break;
                    }

                    if (mapped is not null)
                    {
                        break;
                    }
                }

                if (dirty)
                {
                    PaintUnlocked(force: true);
                }
            }

            if (mapped is { } chosen)
            {
                return chosen;
            }
        }
    }

    internal static bool TryReadKeyScroll(
        InputKey key,
        bool scrollPlainArrows,
        int pageRows,
        out int delta) =>
        ScrollInput.TryKeyScroll(
            key,
            scrollPlainArrows,
            pageRows,
            out delta);

    internal async Task<string?> ReadResumePickerAsync(
        ResumePicker picker,
        Func<string, bool> isLocked,
        Func<string, ResumeGroup?, string?> move,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            CommitLiveUnlocked();
            PauseComposer();
            picker.Density = _log.Layout?.ResumeDensity ?? "comfortable";
            _resumePicker = picker;
        }

        try
        {
            lock (_gate)
            {
                PaintUnlocked(force: true);
            }

            IReadOnlyList<string> previous = [];
            var nextProbe = 0L;
            void RefreshLocks()
            {
                IReadOnlyList<string> visible;
                lock (_gate)
                {
                    visible = picker.VisibleProbeIds;
                    if (Environment.TickCount64 < nextProbe && visible.SequenceEqual(previous))
                    {
                        return;
                    }
                }

                var locked = visible.Where(isLocked).ToArray();
                previous = visible;
                nextProbe = Environment.TickCount64 + 2000;
                lock (_gate)
                {
                    if (picker.UpdateLocks(locked))
                    {
                        PaintUnlocked(force: true);
                    }
                }
            }

            while (!picker.Closed)
            {
                var burst = await ReadAvailableKeysAsync(wake: null, ignorePause: true, RefreshLocks, cancellationToken);
                if (burst is null)
                {
                    continue;
                }

                lock (_gate)
                {
                    foreach (var item in _decoder.Push(burst))
                    {
                        picker.Handle(item);
                        if (picker.Closed || picker.PendingMove is not null)
                        {
                            break;
                        }
                    }

                    if (!picker.Closed && picker.PendingMove is null)
                    {
                        PaintUnlocked(force: true);
                    }
                }

                // Storage and session locks must be acquired outside the renderer lock.
                if (picker.PendingMove is { } request)
                {
                    string? error;
                    try
                    {
                        error = move(request.Id, request.Destination);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                        or System.Data.Common.DbException or InvalidOperationException)
                    {
                        error = "Could not update the session category.";
                    }

                    lock (_gate)
                    {
                        picker.CompleteMove(error);
                        PaintUnlocked(force: true);
                    }
                }
            }

            return picker.ChosenId;
        }
        finally
        {
            lock (_gate)
            {
                _resumePicker = null;
                ResumeComposer();
            }
        }
    }

    internal async Task<string?> ReadOverlayInputAsync(
        string initialText,
        Func<string, int, IRenderable> widget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(initialText);
        ArgumentNullException.ThrowIfNull(widget);
        var buffer = new ComposerBuffer();
        buffer.Replace(ComposerDraft.Literal(initialText));
        lock (_gate)
        {
            _overlayScroll = 0;
        }

        SetOverlay(widget(buffer.Text, buffer.Cursor));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var burst = await ReadAvailableKeysAsync(
                wake: null,
                ignorePause: true,
                cancellationToken);
            if (burst is null)
            {
                continue;
            }

            string? submitted = null;
            var canceled = false;
            lock (_gate)
            {
                var pageRows = ScrollPageRows();
                foreach (var item in _decoder.Push(burst))
                {
                    switch (item)
                    {
                        case InputPaste paste:
                            buffer.Insert(paste.Text);
                            break;
                        case InputWheel wheel:
                            ApplyScrollUnlocked(wheel.Delta);
                            break;
                        case InputKey { Key: ConsoleKey.Escape }:
                            canceled = true;
                            break;
                        case InputKey key when ScrollInput.TryKeyScroll(
                            key,
                            scrollPlainArrows: false,
                            pageRows,
                            out var delta):
                            ApplyScrollUnlocked(delta);
                            break;
                        case InputKey { KeyChar: '?' } when buffer.IsEmpty:
                            buffer.Insert("?");
                            break;
                        case InputKey key:
                            if (buffer.Handle(key) == ComposerAction.Submit)
                            {
                                submitted = buffer.Text;
                            }

                            break;
                        default:
                            break;
                    }

                    if (canceled || submitted is not null)
                    {
                        break;
                    }
                }

                _modalOverlay.Clear();
                _overlayWidget = widget(buffer.Text, buffer.Cursor);
                PaintUnlocked(force: true);
            }

            if (canceled)
            {
                return null;
            }

            if (submitted is not null)
            {
                return submitted;
            }
        }
    }

    private void ApplyVerboseToggleUnlocked(DisplayInput.VerboseToggle toggle)
    {
        switch (toggle)
        {
            case DisplayInput.VerboseToggle.Tools:
                _log.VerboseTools = !_log.VerboseTools;
                AddNoteUnlocked($"Verbose tools  {(_log.VerboseTools ? "On" : "Off")}");
                break;
            case DisplayInput.VerboseToggle.Commands:
                _log.VerboseCommands = !_log.VerboseCommands;
                AddNoteUnlocked($"Verbose commands  {(_log.VerboseCommands ? "On" : "Off")}");
                break;
            default:
                return;
        }

        OnVerboseToggled?.Invoke(toggle);
    }

    private void AddNoteUnlocked(string text)
    {
        _log.Add(TranscriptKind.Note, text);
        WriteFallback(TranscriptKind.Note, text);
    }

    private SessionContent? DispatchUnlocked(
        IInputEvent item,
        int pageRows,
        Func<bool, bool> cycleMode,
        bool checkSize = true)
    {
        if (checkSize && BelowUsableSize(out _, out _))
        {
            return null;
        }

        if (_composerPaused || _overlayWidget is not null && !_fullPageOverlay || _modalOverlay.Count > 0)
        {
            _quickPicker = null;
            return null;
        }

        if (_quickPicker is { } quick)
        {
            quick.Handle(item);
            if (quick.Closed)
            {
                _quickPicker = null;
                if (quick.Chosen is { } chosen)
                {
                    if (quick.Send && !_holdSubmission)
                    {
                        _composer.SeedHistory([chosen.Text]);
                        _quickSubmission = true;
                        return SessionContent.Literal(chosen.Text);
                    }
                    _composer.Insert(chosen.Text);
                    ComposerEdited();
                }
            }
            return null;
        }

        if (_editor is { } editor)
        {
            editor.Handle(item);
            _attachmentPasteRequested = editor.PasteRequested;
            if (editor.Closed)
            {
                _editor = null;
                if (editor.Applied)
                {
                    _composer.Replace(editor.Draft);
                    RefreshPickerUnlocked();
                }

                ComposerEdited();
            }

            return null;
        }

        if (BashPage is { } page)
        {
            page.Handle(item);
            _bashSidebarOverride = page.SidebarOverride;
            if (page.Closed)
            {
                BashPage = null;
            }
            return null;
        }

        if (_pursuePage is { } pursuit)
        {
            var command = pursuit.Handle(item);
            if (pursuit.Closed)
            {
                _pursuePage = null;
            }

            return command is null ? null : SessionContent.Literal(command);
        }

        if (!_fullPageOverlay && !_sideOpen && !_holdSubmission && HandleTranscript(item))
        {
            return null;
        }

        if (!_fullPageOverlay && !_sideOpen && !_holdSubmission && !ChildViewActive
            && BashTaskPage.IsShortcut(item))
        {
            BashPage = CreateBashPage?.Invoke();
            if (BashPage is { } opened)
            {
                opened.SidebarOverride = _bashSidebarOverride;
                opened.Refresh();
            }
            return null;
        }

        if (!_fullPageOverlay && !_sideOpen && !_holdSubmission
            && item is InputKey { Key: ConsoleKey.F9, Modifiers: ConsoleModifiers.None })
        {
            ShowPursuePage();
            return null;
        }

        if (!_fullPageOverlay && !_sideOpen && !ChildViewActive
            && item is InputKey { Key: ConsoleKey.F8, Modifiers: ConsoleModifiers.None })
        {
            OpenEditorUnlocked();
            return null;
        }

        if (ChildSessionsEnabled && !_fullPageOverlay && !_sideOpen
            && item is InputKey { Key: ConsoleKey.F7, Modifiers: ConsoleModifiers.None })
        {
            return _holdSubmission ? null : SessionContent.Literal("/child");
        }

        if (ChildViewActive && !_fullPageOverlay && !_sideOpen)
        {
            return item switch
            {
                InputKey { Key: ConsoleKey.Escape, Modifiers: ConsoleModifiers.None } => SessionContent.Literal("/child parent"),
                InputKey key when ScrollInput.TryKeyScroll(key, true, pageRows, out var delta) => ScrollChildUnlocked(delta),
                InputWheel wheel => ScrollChildUnlocked(wheel.Delta),
                _ => null
            };
        }

        if (item is InputKey { Key: ConsoleKey.F6, Modifiers: ConsoleModifiers.None }
            && !_fullPageOverlay && !_sideOpen)
        {
            _quickOpenRequested = !_holdSubmission;
            return null;
        }

        if (_fullPageOverlay)
        {
            return DispatchFullPageUnlocked(item, pageRows);
        }

        if (_sideOpen)
        {
            return DispatchSideUnlocked(item);
        }

        switch (item)
        {
            case InputPaste paste:
                _composer.Insert(paste.Text);
                ComposerEdited();
                return null;
            case InputWheel wheel:
                _scrollBack = Math.Max(0, _scrollBack + wheel.Delta);
                return null;
            case InputKey key:
                if (DisplayInput.TryToggleVerbose(
                    key,
                    _composer.IsEmpty,
                    _picker is not null,
                    out var verboseToggle))
                {
                    ApplyVerboseToggleUnlocked(verboseToggle);
                    return null;
                }

                if (ScrollInput.TryKeyScroll(
                    key,
                    scrollPlainArrows: false,
                    pageRows,
                    out var delta))
                {
                    _scrollBack = Math.Max(0, _scrollBack + delta);
                    return null;
                }

                return HandleComposerKeyUnlocked(key, cycleMode);
            default:
                return null;
        }
    }

    private SessionContent? ScrollChildUnlocked(int delta)
    {
        _scrollBack = Math.Max(0, _scrollBack + delta);
        return null;
    }

    private SessionContent? DispatchFullPageUnlocked(IInputEvent item, int pageRows)
    {
        switch (item)
        {
            case InputWheel wheel:
                _pageScroll = Math.Max(0, _pageScroll - wheel.Delta);
                return null;
            case InputKey key when IsFullPageClose(key):
                CloseFullPageUnlocked();
                return null;
            case InputKey key when ScrollInput.TryKeyScroll(
                key,
                scrollPlainArrows: true,
                pageRows,
                out var delta):
                _pageScroll = Math.Max(0, _pageScroll - delta);
                return null;
            default:
                return null;
        }
    }

    private static bool IsFullPageClose(InputKey key) =>
        key.Modifiers == ConsoleModifiers.None
        && (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.Q || key.KeyChar is 'q' or 'Q');

    private void CloseFullPageUnlocked()
    {
        _fullPageOverlay = false;
        _pageScroll = 0;
        _overlayScroll = 0;
        _overlayFollowRow = -1;
        _overlayWidget = null;
        _modalOverlay.Clear();
    }

    private SessionContent? HandleComposerKeyUnlocked(InputKey key, Func<bool, bool> cycleMode)
    {
        if (_picker is not null
            && key.Key == ConsoleKey.Tab
            && !key.Modifiers.HasFlag(ConsoleModifiers.Shift))
        {
            _composer.ReplaceText(_picker.CompletedText);
            ComposerEdited();
            return null;
        }

        if (!_holdSubmission && key.Key == ConsoleKey.Enter && key.Modifiers == ConsoleModifiers.None
            && _composer.Text.Trim().Equals("/copy", StringComparison.OrdinalIgnoreCase))
        {
            TryCopyCommand(_composer.Text);
            return null;
        }

        // A slash command with no completion left is not a place to switch mode.
        if (_picker is null
            && key.Key == ConsoleKey.Tab
            && _composer.Text.StartsWith('/'))
        {
            return null;
        }

        if (_picker is not null
            && key.Key == ConsoleKey.Enter
            && !_picker.IsExact(_composer.Text))
        {
            _composer.ReplaceText(_picker.CompletedText);
            ComposerEdited();
            return null;
        }

        if (_picker is not null && key.Key == ConsoleKey.UpArrow)
        {
            _picker = _picker.Move(-1);
            return null;
        }

        if (_picker is not null && key.Key == ConsoleKey.DownArrow)
        {
            _picker = _picker.Move(1);
            return null;
        }

        var previousText = _composer.Text;
        var previousAttachmentCount = _composer.AttachmentCount;
        var action = _composer.Handle(key);
        switch (action)
        {
            case ComposerAction.Submit when _holdSubmission:
                // The text stays in the composer and is sent with a later Enter.
                break;
            case ComposerAction.Submit:
                var text = _composer.Text;
                if (TryCopyCommand(text))
                {
                    return null;
                }
                if (IsQuickCommand(text))
                {
                    _composer.ClearText();
                    _picker = null;
                    ComposerEdited();
                    _quickOpenRequested = true;
                    return null;
                }

                if (IsEditCommand(text))
                {
                    _composer.ClearText();
                    _picker = null;
                    ComposerEdited();
                    OpenEditorUnlocked();
                    return null;
                }

                if (SessionCommand.TryParse(text.Trim(), out var pursueCommand)
                    && pursueCommand.Verb == SessionVerb.Pursue
                    && pursueCommand.Argument.Equals("view", StringComparison.OrdinalIgnoreCase))
                {
                    _composer.ClearText();
                    ComposerEdited();
                    ShowPursuePage();
                    return null;
                }

                var commandInput = SessionCommand.TryParse(text.Trim(), out _);
                var draft = commandInput ? SessionContent.Literal(text) : ComposerContent.ToSession(_composer.Draft);
                if (commandInput || _composer.AttachmentCount == 0)
                {
                    _composer.RememberAndClearText();
                    if (commandInput)
                    {
                        ComposerEdited();
                    }
                }
                else
                {
                    _composer.Clear();
                }

                _picker = null;
                _scrollBack = 0;
                return draft;
            case ComposerAction.PasteAttachment:
                _attachmentPasteRequested = true;
                break;
            case ComposerAction.CycleMode:
            case ComposerAction.CycleModeBackward:
                _composer.PlanMode = cycleMode(action == ComposerAction.CycleModeBackward);
                _chrome.PlanMode = _composer.PlanMode;
                break;
            case ComposerAction.ShowHelp:
                WriteHelpUnlocked();
                break;
            case ComposerAction.None:
                break;
            default:
                break;
        }

        if ((!string.Equals(previousText, _composer.Text, StringComparison.Ordinal)
                || previousAttachmentCount != _composer.AttachmentCount)
            && key.Key is not ConsoleKey.UpArrow and not ConsoleKey.DownArrow
            && !(key.Modifiers.HasFlag(ConsoleModifiers.Control)
                && key.Key is ConsoleKey.P or ConsoleKey.N))
        {
            ComposerEdited();
        }

        return null;
    }

    private void OpenEditorUnlocked() =>
        _editor = new FullScreenEditor(_composer.Draft, _composer.PlanMode, _composer.CustomMode);

    private static bool IsEditCommand(string text) =>
        SessionCommand.TryParse(text.Trim(), out var command)
        && command.Verb == SessionVerb.Edit
        && command.Argument.Length == 0;

    private static bool IsQuickCommand(string text) =>
        SessionCommand.TryParse(text.Trim(), out var command)
        && command.Verb == SessionVerb.Quick
        && command.Argument.Length == 0;

    private void WriteHelpUnlocked()
    {
        CommitLiveUnlocked();
        AddHelpUnlocked(
            "/btw         Side question; not saved. Esc or Ctrl+C closes, X clears",
            "Enter        Submit; queue while working",
            "F2           Expand, cycle or fold foreground Bash output",
            "F3           Transcript content visibility",
            "Ctrl+B       Background Bash tasks and logs",
            "F4           Transcript layout and folding preferences",
            "F5           Browse cards; C selects messages for Markdown copy",
            "/copy range  Arrows move, Shift or Space extends, Up/Down at edges changes message",
            "Drag Text    Enter or click the highlight to copy Markdown, Esc cancels",
            "Copy Mode    Click to select; click the selection or press Enter to copy Markdown",
            "F6           Quick prompts; Tab: Fill / Send",
            "F7           Inspect child sessions; Esc returns to parent",
            "F8           Full-screen editor; F8 or Ctrl+S applies, Esc cancels",
            "F10          Toggle sidebar; F12 cycles available tabs",
            "Shift+F12    Next sidebar page",
            "F9           Pursue checks and evidence; /pursue view also opens",
            "Empty Enter  Send the queue now",
            "Queue        Stays above the composer; sends after this tool or turn",
            "Ctrl+J       Newline",
            "Ctrl+V       Paste clipboard attachments",
            "\\ Enter      Newline",
            "Tab          Cycle modes, or complete / and arguments",
            "Shift+Tab    Cycle modes backward",
            "?            Shortcuts when empty",
            "Ctrl+O       Toggle verbose tool results",
            "Ctrl+G       Toggle verbose command output",
            "Up/Down      Move cursor; at edge, browse prompt history",
            "PageUp       Scroll transcript (also PageDown and wheel)",
            "Shift+Drag   Select terminal text (Option or Fn on some macOS terminals)");
        foreach (var option in _slashOptions)
        {
            var aliases = option.Keys
                .Where(key => !string.Equals(key, option.Name, StringComparison.OrdinalIgnoreCase))
                .Select(key => "/" + key);
            var names = "/" + option.Name;
            var extra = string.Join("  ", aliases);
            if (extra.Length > 0)
            {
                names += "  " + extra;
            }

            AddHelpUnlocked($"{names,-28}{option.Help}");
        }

        AddHelpUnlocked("Ctrl+C      Return the message before output; otherwise stop. Idle clears, twice exits");
        PaintUnlocked(force: true);
    }

    private void RefreshPickerUnlocked()
    {
        // A recalled slash command must keep Up/Down on history. Editing it
        // leaves history and opens the picker again.
        if (ChildViewActive || _composer.BrowsingHistory || _modalOverlay.Count > 0 || _overlayWidget is not null)
        {
            _picker = null;
            return;
        }

        _picker = SlashPicker.Refresh(_composer.Text, _slashOptions, _picker);
    }

    private void Add(TranscriptKind kind, string text)
    {
        lock (_gate)
        {
            CommitLiveUnlocked();
            var displayText = AttachmentMarkerText.Display(text);
            _log.Add(kind, displayText);
            WriteFallback(kind, displayText);
            PaintUnlocked(force: true);
        }
    }

    private void AddHelpUnlocked(params string[] lines)
    {
        foreach (var line in lines)
        {
            _log.Add(TranscriptKind.Note, line);
            WriteFallback(TranscriptKind.Note, line);
        }
    }

    private void OpenLiveUnlocked(TranscriptKind kind)
    {
        if (_streamKind == kind.ToString())
        {
            return;
        }

        CommitLiveUnlocked();
        _streamKind = kind.ToString();
    }

    private void CommitLiveUnlocked()
    {
        if (_streamKind is not null && !Framed && FallbackStreamVisible(_streamKind))
        {
            Console.WriteLine();
        }

        _log.CommitLive();
        _reasoningText.Reset();
        _streamKind = null;
        _toolNames.Clear();
    }

    private void DiscardLiveUnlocked()
    {
        _log.DiscardLive();
        _reasoningText.Reset();
        _streamKind = null;
        _toolNames.Clear();
    }

    private void PaintUnlocked(bool force)
    {
        if (_rebuildingView)
        {
            return;
        }

        force |= RefreshSyntaxUnlocked();
        if (!Framed)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (BelowUsableSize(out var width, out var height))
        {
            var sizeChanged = width != _paintedWidth || height != _paintedHeight;
            if (!force && !sizeChanged && now - _lastPaint < PaintBudget)
            {
                return;
            }

            PaintTooSmallUnlocked(width, height, now);
            return;
        }

        if (!force && now - _lastPaint < PaintBudget)
        {
            return;
        }

        _chrome.TickSpinner(now);
        TickSideSpinner(now);
        RefreshRetryCaptionUnlocked(now);
        if (_resumePicker is not null)
        {
            _painter.PaintFrame(_resumePicker.Paint(width, height), width, height,
                resetFrame: width != _paintedWidth || height != _paintedHeight);
            _paintedWidth = width;
            _paintedHeight = height;
            _lastPaint = now;
            return;
        }

        if ((BashPage is not null || _pursuePage is not null) && !_composerPaused && _overlayWidget is null && _modalOverlay.Count == 0)
        {
            _painter.PaintFrame(BashPage?.Paint(width, height) ?? PursueFrameUnlocked(width, height, now), width, height,
                resetFrame: width != _paintedWidth || height != _paintedHeight);
            _paintedWidth = width;
            _paintedHeight = height;
            _lastPaint = now;
            return;
        }

        if (_startupPage && _overlayWidget is null && _modalOverlay.Count == 0 && !_composerPaused)
        {
            PaintStartupUnlocked(width, height, now);
            return;
        }

        if (_quickPicker is not null && !_composerPaused && _overlayWidget is null && _modalOverlay.Count == 0)
        {
            var quickLines = _quickPicker.Paint(width, height);
            var frame = Enumerable.Range(0, height)
                .Select(row => row < quickLines.Count ? quickLines[row] : PaintLine.Blank).ToArray();
            _painter.PaintFrame(frame, width, height,
                resetFrame: width != _paintedWidth || height != _paintedHeight);
            _paintedWidth = width;
            _paintedHeight = height;
            _lastPaint = now;
            return;
        }
        if (_editor is not null && !_composerPaused && _overlayWidget is null && _modalOverlay.Count == 0)
        {
            var editorView = _editor.Paint(width, height);
            _painter.PaintFrame(editorView.Lines, width, height,
                resetFrame: width != _paintedWidth || height != _paintedHeight,
                cursor: (editorView.CursorRow, editorView.CursorColumn));
            _paintedWidth = width;
            _paintedHeight = height;
            _lastPaint = now;
            return;
        }

        if (_fullPageOverlay && _overlayWidget is not null)
        {
            PaintFullPageUnlocked(width, height, now);
            return;
        }

        if (_menuRow >= 0 && _log.Layout is { } layout && !_composerPaused && _overlayWidget is null && _modalOverlay.Count == 0)
        {
            var menu = _statusMenu.Page is not null
                ? PaintStatusLineMenu(width, height)
                : _visibilityMenu
                ? PaintVisibility(width, height)
                : _sidebarMenu?.Paint(layout.SessionSidebar ?? SessionSidebarOptions.Default, _menuRow, width, height, _preferences?.Error)
                    ?? LayoutMenu.Paint(VisibleLayout(layout), _menuRow, width, height, _preferences?.Error, _statusMenu.Settings.Enabled);
            _painter.PaintFrame(menu, width, height, resetFrame: true);
            _paintedWidth = width;
            _paintedHeight = height;
            _lastPaint = now;
            return;
        }

        var composerView = ProjectComposer(width, ShellLayout.MaxComposerRows);
        var overlay = OverlayLines(width);
        var queue = QueueLines(width);
        var todos = TodoLines(width);
        var progressWanted = string.IsNullOrWhiteSpace(_chrome.Progress) ? 0 : 1;
        var regions = ShellLayout.Measure(
            _log.Layout is { TodoSidebar: true },
            width,
            height,
            composerView.Lines.Count,
            overlay.Count,
            queue.Count,
            progressWanted,
            todos.Count,
            minimumComposerRows: MinimumComposerRows);
        if (composerView.Lines.Count > regions.ComposerRows)
        {
            composerView = ProjectComposer(width, regions.ComposerRows);
        }

        if (!_sideOpen)
        {
            FollowOverlay(overlay, regions.OverlayRows);
            overlay = _overlayWidget is not null
                ? WindowCardLines(overlay, regions.OverlayRows, ref _overlayScroll)
                : WindowLines(overlay, regions.OverlayRows, ref _overlayScroll);
        }

        if (queue.Count > regions.QueueRows)
        {
            queue = QueueCard.Compact(_queueItems, width, regions.QueueRows);
        }

        _paintedRegions = regions;
        var sidebarWidth = regions.SidebarWidth;
        _paintedTabs = sidebarWidth > 0 ? Tabs : null;
        var viewportWidth = regions.Width - sidebarWidth;
        var transcriptWidth = Math.Max(1, viewportWidth - TranscriptScrollbar.Columns);
        _scrollBack = _scrollAnchor.Resolve(
            transcriptWidth,
            _log,
            regions.TranscriptRows,
            _scrollBack);
        _scrollBack = _log.ClampScroll(transcriptWidth, regions.TranscriptRows, _scrollBack);
        var transcript = TranscriptScrollbar.Apply(
            TranscriptRows(transcriptWidth, regions.TranscriptRows),
            viewportWidth,
            _log.RowCount(transcriptWidth),
            _scrollBack);
        if (sidebarWidth > 0)
        {
            transcript = SessionSidebar.Attach(transcript, _todoItems, sidebarWidth,
                _chrome, _log.Layout is { SidebarSession: true }, _showTodoBar, _sidebarPage, _log.Layout?.TodoSpacing ?? 1,
                _paintedTabs, _log.Layout?.SidebarDetail, SidebarSections(), _log.Layout?.SessionSidebar);
        }
        var resetFrame = regions.Width != _paintedWidth || regions.Height != _paintedHeight;
        _painter.Paint(
            regions,
            transcript,
            overlay,
            TranscriptStatus(regions.Width),
            queue,
            composerView,
            resetFrame,
            progressWanted == 0 ? null : _chrome.ProgressLine(regions.Width),
            todos,
            showCursor: _range is null && _selectedMessage is null && !_browsing && !_composerPaused && !_sideOpen && !ChildViewActive);
        _paintedWidth = regions.Width;
        _paintedHeight = regions.Height;
        _lastPaint = now;
    }

    private void PaintFullPageUnlocked(int width, int height, DateTimeOffset now)
    {
        var body = _overlayWidget is null
            ? []
            : WidgetPaint.CardLines(_overlayWidget, width);
        var barred = body.Count > height;
        if (barred)
        {
            // Rendered again one gap and one bar column narrower, so the page
            // reflows only when it needs a bar.
            body = WidgetPaint.CardLines(_overlayWidget!, Math.Max(1, width - TranscriptScrollbar.Columns));
        }

        var frame = new PaintLine[height];
        var start = Math.Clamp(_pageScroll, 0, Math.Max(0, body.Count - 1));
        _pageScroll = start;
        for (var row = 0; row < height; row++)
        {
            var source = start + row;
            frame[row] = source < body.Count ? body[source].Fit(width) : PaintLine.Blank;
        }

        if (barred)
        {
            frame = [.. TranscriptScrollbar.Apply(frame, width, body.Count, Math.Max(0, body.Count - height - start))];
        }

        _painter.PaintFrame(
            frame,
            width,
            height,
            resetFrame: width != _paintedWidth || height != _paintedHeight);
        _paintedWidth = width;
        _paintedHeight = height;
        _lastPaint = now;
    }

    private void PaintStartupUnlocked(int width, int height, DateTimeOffset now)
    {
        if (now - _startupSpinnerAt >= ProgressSpinner.Interval)
        {
            _startupFrame++;
            _startupSpinnerAt = now;
        }

        var frame = StartupPage.Paint(
            width,
            height,
            ProgressSpinner.Frame(_startupFrame),
            _chrome.Progress,
            _startupItems);
        _painter.PaintFrame(
            frame,
            width,
            height,
            resetFrame: width != _paintedWidth || height != _paintedHeight);
        _paintedWidth = width;
        _paintedHeight = height;
        _lastPaint = now;
    }

    private void ApplyUsageUnlocked(
        TokenUsage? usage,
        TokenUsage? cumulativeUsage,
        int contextWindow)
    {
        _lastUsage = usage;
        _cumulativeUsage = cumulativeUsage;
        _chrome.Usage = UsageText.Format(usage, cumulativeUsage, contextWindow);
        _chrome.UsageTotal = UsageText.FormatTotal(cumulativeUsage);
        ApplyCustomUsageUnlocked(usage, cumulativeUsage, contextWindow);
    }

    private void ApplyCustomUsageUnlocked(
        TokenUsage? usage,
        TokenUsage? cumulativeUsage,
        int contextWindow)
    {
        _chrome.RemainingTokens = usage is not null && contextWindow > 0
            ? $"{Math.Max(0, contextWindow - usage.TotalTokenCount)}" : "";
        _chrome.RequestReasoning = UsageText.FormatScoped(usage?.ReasoningTokenCount, "Reasoning");
        _chrome.SessionReasoning = UsageText.FormatScoped(cumulativeUsage?.ReasoningTokenCount, "Reasoning");
        _chrome.ContextFraction = usage is not null && contextWindow > 0
            ? Math.Clamp((double)usage.TotalTokenCount / contextWindow, 0, 1)
            : null;
        _chrome.ContextUsed = UsageText.FormatContextUsed(usage, contextWindow);
        _chrome.ContextLeft = UsageText.FormatContextLeft(usage, contextWindow);
        _chrome.ContextTokens = UsageText.FormatContextTokens(usage, contextWindow);
        _chrome.RequestInput = UsageText.FormatScoped(usage?.InputTokenCount, "Request In");
        _chrome.RequestOutput = UsageText.FormatScoped(usage?.OutputTokenCount, "Request Out");
        _chrome.RequestTotal = UsageText.FormatScoped(usage?.TotalTokenCount, "Request");
        _chrome.SessionInput = UsageText.FormatScoped(cumulativeUsage?.InputTokenCount, "Session In");
        _chrome.SessionOutput = UsageText.FormatScoped(cumulativeUsage?.OutputTokenCount, "Session Out");
        _chrome.SessionTotal = UsageText.FormatScoped(cumulativeUsage?.TotalTokenCount, "Session");
        _statusContext = usage is null ? null : (usage.TotalTokenCount, false);
        UpdateCompactionHeadroomUnlocked();
    }

    private void UpdateCompactionHeadroomUnlocked()
    {
        _chrome.CompactionHeadroom = _chrome.CompactionLimit > 0 && _statusContext is { } context
            ? Math.Max(0, _chrome.CompactionLimit - context.Tokens) : null;
        _chrome.CompactionHeadroomEstimated = _statusContext is { Estimated: true };
    }

    private static bool BelowUsableSize(out int width, out int height)
    {
        if (!ScreenSize.TryRead(out width, out height))
        {
            return false;
        }

        return BelowUsableSize(width, height);
    }

    private static bool BelowUsableSize(int width, int height) =>
        width < ShellLayout.MinUsableWidth || height < ShellLayout.MinUsableHeight;

    private void PaintTooSmallUnlocked(int width, int height, DateTimeOffset now)
    {
        var message = $"Terminal too small - resize to at least "
            + $"{ShellLayout.MinUsableWidth}x{ShellLayout.MinUsableHeight} "
            + $"(currently {width}x{height})";
        var paintWidth = Math.Max(1, width);
        var paintHeight = Math.Max(1, height);
        _painter.PaintFrame(
            FrameRows.Notice(paintWidth, paintHeight, message),
            paintWidth,
            paintHeight,
            resetFrame: width != _paintedWidth || height != _paintedHeight);
        _paintedWidth = width;
        _paintedHeight = height;
        _lastPaint = now;
    }

    private SessionContent? DispatchSideUnlocked(IInputEvent item)
    {
        switch (item)
        {
            case InputPaste:
                return null;
            case InputWheel wheel:
                ScrollSide(-wheel.Delta);
                return null;
            case InputKey key when IsSideDismiss(key):
                _sideOpen = false;
                return null;
            case InputKey key when IsSideClear(key):
                _sideOpen = false;
                _side = SideQuestionSnapshot.Empty;
                _sideClearRequested = true;
                return null;
            case InputKey key when IsSideCancel(key):
                _sideOpen = false;
                _sideCancelRequested = true;
                return null;
            case InputKey key when key.Modifiers == ConsoleModifiers.None && key.Key == ConsoleKey.LeftArrow:
                MoveSide(-1);
                return null;
            case InputKey key when key.Modifiers == ConsoleModifiers.None && key.Key == ConsoleKey.RightArrow:
                MoveSide(1);
                return null;
            // Page by the rows inside the pinned frame, not by the whole card,
            // so a page never skips answer text.
            case InputKey key when ScrollInput.TryKeyScroll(
                key,
                scrollPlainArrows: true,
                MaxSideRows - 2,
                out var delta):
                ScrollSide(-delta);
                return null;
            default:
                return null;
        }
    }

    private static bool IsSideDismiss(InputKey key) =>
        key.Modifiers == ConsoleModifiers.None
        && (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Spacebar);

    private static bool IsSideClear(InputKey key) =>
        key.Modifiers == ConsoleModifiers.None
        && (key.Key == ConsoleKey.X || key.KeyChar is 'x' or 'X');

    private static bool IsSideCancel(InputKey key) =>
        key.KeyChar == '\u0003'
        || (key.Key == ConsoleKey.C
            && key.Modifiers.HasFlag(ConsoleModifiers.Control)
            && !key.Modifiers.HasFlag(ConsoleModifiers.Alt)
            && !key.Modifiers.HasFlag(ConsoleModifiers.Shift));

    private void MoveSide(int direction)
    {
        if (_side is null)
        {
            return;
        }

        var last = Math.Max(0, SideQuestionWidget.SlotCount(_side) - 1);
        var next = Math.Clamp(_sideIndex + direction, 0, last);
        if (next == _sideIndex)
        {
            return;
        }

        _sideIndex = next;
        _sideScroll = 0;
        _sideStick = false;
    }

    private void ScrollSide(int delta)
    {
        _sideScroll = Math.Max(0, _sideScroll + delta);
        _sideStick = false;
    }

    private IReadOnlyList<PaintLine> SideLines(int width)
    {
        if (_side is null)
        {
            return [];
        }

        var lines = WidgetPaint.CardLines(
            SideQuestionWidget.Create(_side, _sideIndex, _sideSpinnerFrame),
            width);
        var max = Math.Max(0, lines.Count - MaxSideRows);
        if (_sideStick)
        {
            _sideScroll = max;
        }
        else
        {
            _sideScroll = Math.Clamp(_sideScroll, 0, max);
            _sideStick = _sideScroll >= max;
        }

        return WindowCardLines(lines, MaxSideRows, ref _sideScroll);
    }

    private void ApplyScrollUnlocked(int towardTop)
    {
        if (!TryScrollOverlayUnlocked(towardTop))
        {
            _scrollBack = Math.Max(0, _scrollBack + towardTop);
        }
    }

    private int ScrollPageRows()
    {
        var regions = CurrentRegions();
        if (OverlayHiddenRows(regions) > 0)
        {
            // A card overlay pins its frame, so a page moves the rows between
            // the borders; other content pages the whole slot.
            var framed = _overlayWidget is not null && regions.OverlayRows >= 3;
            return Math.Max(1, regions.OverlayRows - (framed ? 2 : 1));
        }

        return Math.Max(1, regions.TranscriptRows - 1);
    }

    private bool TryScrollOverlayUnlocked(int towardTop)
    {
        var hidden = OverlayHiddenRows(CurrentRegions());
        if (!MoveOverlayScroll(_overlayScroll, hidden, towardTop, out var next))
        {
            return false;
        }

        _overlayScroll = next;
        return true;
    }

    private int OverlayHiddenRows(ShellRegions regions)
    {
        if (_fullPageOverlay || _sideOpen || (_overlayWidget is null && _modalOverlay.Count == 0))
        {
            return 0;
        }

        _ = ScreenSize.TryRead(out var width, out _);
        return Math.Max(0, OverlayLines(width).Count - regions.OverlayRows);
    }

    private void FollowOverlay(IReadOnlyList<PaintLine> lines, int rows)
    {
        var anchor = FindFollowRow(lines);
        if (anchor < 0)
        {
            _overlayFollowRow = -1;
            return;
        }

        if (anchor == _overlayFollowRow)
        {
            return;
        }

        _overlayScroll = _overlayWidget is not null
            ? RevealCard(_overlayScroll, rows, anchor, lines.Count)
            : Reveal(_overlayScroll, rows, anchor, lines.Count);
        _overlayFollowRow = anchor;
    }

    // The layout keeps a transcript floor, so a tall question is clipped to the
    // overlay slot. Offset zero is the top of that card.
    internal static bool MoveOverlayScroll(int scroll, int hidden, int towardTop, out int next)
    {
        if (hidden <= 0)
        {
            next = 0;
            return false;
        }

        next = Math.Clamp(scroll - towardTop, 0, hidden);
        return next != scroll;
    }

    internal static int FindFollowRow(IReadOnlyList<PaintLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var choice = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var markup = lines[i].Markup;
            if (markup.Contains("]|[/]", StringComparison.Ordinal))
            {
                return i;
            }

            if (choice < 0 && markup.Contains("]>[/]", StringComparison.Ordinal))
            {
                choice = i;
            }
        }

        return choice;
    }

    internal static int Reveal(int scroll, int rows, int anchor, int lineCount)
    {
        var max = Math.Max(0, lineCount - Math.Max(rows, 1));
        scroll = Math.Clamp(scroll, 0, max);
        if (rows < 1 || anchor < 0)
        {
            return scroll;
        }

        if (anchor < scroll)
        {
            return anchor;
        }

        var lastVisible = scroll + rows - 1;
        if (anchor > lastVisible)
        {
            return Math.Min(anchor - rows + 1, max);
        }

        return scroll;
    }

    // Follow math for a card window: the first and last rows are pinned, so the
    // anchor and the visible rows are expressed inside the frame.
    internal static int RevealCard(int scroll, int rows, int anchor, int lineCount) =>
        rows >= 3 && lineCount >= 3
            ? Reveal(scroll, rows - 2, anchor - 1, lineCount - 2)
            : Reveal(scroll, rows, anchor, lineCount);

    internal static IReadOnlyList<PaintLine> WindowLines(
        IReadOnlyList<PaintLine> lines,
        int rows,
        ref int scroll)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (rows < 1 || lines.Count <= rows)
        {
            scroll = 0;
            return lines;
        }

        scroll = Math.Clamp(scroll, 0, lines.Count - rows);
        var window = new PaintLine[rows];
        for (var i = 0; i < window.Length; i++)
        {
            window[i] = lines[scroll + i];
        }

        return window;
    }

    // Windows a card that owns a rounded frame. The first and last rows stay
    // pinned (title and bottom border); only the rows between them scroll. A
    // card that fits is returned unchanged.
    internal static IReadOnlyList<PaintLine> WindowCardLines(
        IReadOnlyList<PaintLine> lines,
        int rows,
        ref int scroll)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (rows < 3 || lines.Count <= rows)
        {
            return WindowLines(lines, rows, ref scroll);
        }

        scroll = Math.Clamp(scroll, 0, lines.Count - rows);
        var window = new PaintLine[rows];
        window[0] = lines[0];
        for (var i = 1; i < rows - 1; i++)
        {
            window[i] = lines[scroll + i];
        }

        window[rows - 1] = lines[^1];
        return window;
    }

    private IReadOnlyList<PaintLine> OverlayLines(int width)
    {
        if (_sideOpen && _side is not null)
        {
            return SideLines(width);
        }

        if (_overlayWidget is not null)
        {
            return WidgetPaint.CardLines(_overlayWidget, width,
                _overlayWidget is ApprovalWidget ? TranscriptCard.Background(TranscriptKind.Approval) : Theme.CardBg);
        }

        if (_modalOverlay.Count > 0)
        {
            var lines = new List<PaintLine>();
            foreach (var line in _modalOverlay)
            {
                lines.Add(PaintLine.Colored(Theme.Review, TextWidth.Truncate("  " + line, width)));
            }

            return lines;
        }

        return _picker is null ? BashLines(width) : _picker.Paint(width);
    }

    private IReadOnlyList<PaintLine> QueueLines(int width)
    {
        var card = QueueCard.TryCreate(_queueItems, width);
        var lines = card is null ? [] : WidgetPaint.CardLines(card, width);
        return lines.Count > ShellLayout.MaxQueueRows
            ? QueueCard.Compact(_queueItems, width, ShellLayout.MaxQueueRows)
            : lines;
    }

    internal IReadOnlyList<PaintLine> TodoLines(int width) =>
        _childRows.Select(row => PaintLine.Colored(Theme.Chrome, row).Fit(width))
            .Concat(_showTodoBar && _log.Layout is not { TodoSidebar: true }
                ? TodoBar.Lines(_todoItems, width, _todoBarRows) : []).ToArray();

    internal ComposerView ProjectComposer(int width, int maximumRows)
    {
        if (ChildViewActive)
        {
            var child = _childSessions.FirstOrDefault(item => item.Id == ChildFocus);
            var shortId = ChildFocus is null ? string.Empty : ChildFocus[..Math.Min(8, ChildFocus.Length)];
            var identity = child is null ? "Child" : $"Child {shortId} · {child.Agent} · {child.Label}";
            const string navigation = "Esc: parent · F7: children";
            var label = TextWidth.Truncate(TerminalText.SanitizeLine(identity),
                Math.Max(0, width - TextWidth.Measure(navigation) - 3));
            return new ComposerView([PaintLine.Colored(Theme.Muted, $"{label} · {navigation}").Fit(width)], 0, 0);
        }
        return _composer.Project(width, maximumRows);
    }

    private int MinimumComposerRows => !ChildViewActive && _composer.AttachmentCount > 0 ? 2 : 1;

    private ShellRegions CurrentRegions()
    {
        _ = ScreenSize.TryRead(out var width, out var height);
        var composerView = ProjectComposer(width, ShellLayout.MaxComposerRows);
        var progressWanted = string.IsNullOrWhiteSpace(_chrome.Progress) ? 0 : 1;
        return ShellLayout.Measure(
            _log.Layout is { TodoSidebar: true },
            width,
            height,
            composerView.Lines.Count,
            OverlayLines(width).Count,
            QueueLines(width).Count,
            progressWanted,
            TodoLines(width).Count,
            minimumComposerRows: MinimumComposerRows);
    }

    private void SetTurnActivityUnlocked(string activity, string progress)
    {
        if (!IsRetryCaption(progress))
        {
            ClearRetryUnlocked();
        }

        _chrome.Activity = activity;
        _chrome.Progress = progress;
        RefreshTokenEstimateUnlocked();
    }

    private void RefreshRetryCaptionUnlocked(DateTimeOffset now)
    {
        if (_retryUntil is not { } deadline)
        {
            return;
        }

        _chrome.ReplaceProgress(ProgressText.Retrying(_retryAttempt, deadline - now));
    }

    private void ClearRetryUnlocked()
    {
        _retryUntil = null;
        _retryAttempt = 0;
    }

    private static bool IsRetryCaption(string progress) =>
        progress.StartsWith("Retrying", StringComparison.Ordinal);

    private bool SideWaiting() =>
        _sideOpen
        && _side is { Running: true } side
        && side.LiveAnswer.Length == 0
        && !string.IsNullOrEmpty(side.PendingQuestion)
        && _sideIndex >= side.Exchanges.Count;

    private bool SideSpinnerDue(DateTimeOffset now) =>
        SideWaiting()
        && (_sideSpinnerAt == default || now - _sideSpinnerAt >= ProgressSpinner.Interval);

    private void TickSideSpinner(DateTimeOffset now)
    {
        if (!SideWaiting())
        {
            _sideSpinnerFrame = 0;
            _sideSpinnerAt = default;
            return;
        }

        if (_sideSpinnerAt == default)
        {
            _sideSpinnerAt = now;
            return;
        }

        if (now - _sideSpinnerAt < ProgressSpinner.Interval)
        {
            return;
        }

        _sideSpinnerFrame++;
        _sideSpinnerAt = now;
    }

    private void RefreshTokenEstimateUnlocked()
    {
        _chrome.StatusTokenEstimate = _streamedTokens > 0 && (_chrome.Progress == ProgressText.Thinking
            || _chrome.Progress == ProgressText.Writing) ? UsageText.FormatEstimate(_streamedTokens) : "";
        _chrome.TokenEstimate = _showEstimatedTokens ? _chrome.StatusTokenEstimate : "";
    }

    private bool FallbackStreamVisible(string streamKind) =>
        !string.Equals(streamKind, nameof(TranscriptKind.Thinking), StringComparison.Ordinal)
        || _log.VerboseThinking;

    private bool Framed => _screen is { IsActive: true };

    private bool ShowsApprovalUnlocked(bool review) =>
        review ? _log.VerboseReview : _log.VerboseApprovals;

    private void WriteFallback(TranscriptKind kind, string text, string? toolName = null)
    {
        if (Framed)
        {
            return;
        }

        var visible = _log.InlineText(kind, text, toolName);
        if (visible is null)
        {
            return;
        }

        TranscriptFallback.Write(kind, visible);
    }

    private void WriteFallbackDelta(TranscriptKind kind, string text)
    {
        if (!Framed)
        {
            TranscriptFallback.WriteDelta(kind, text);
        }
    }

    private Task<List<ConsoleKeyInfo>?> ReadAvailableKeysAsync(
        Task? wake,
        bool ignorePause,
        CancellationToken cancellationToken) =>
        ReadAvailableKeysAsync(wake, ignorePause, null, cancellationToken);

    private async Task<List<ConsoleKeyInfo>?> ReadAvailableKeysAsync(
        Task? wake,
        bool ignorePause,
        Action? refresh,
        CancellationToken cancellationToken)
    {
        var discardQueued = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            refresh?.Invoke();

            var pollDelay = PollMilliseconds;
            var paused = false;
            var tooSmall = false;
            lock (_gate)
            {
                paused = !ignorePause && _composerPaused;
                if (!paused && _press is not null)
                {
                    pollDelay = DragPollMilliseconds;
                }
                var haveSize = ScreenSize.TryRead(out var pollWidth, out var pollHeight);
                tooSmall = haveSize && BelowUsableSize(pollWidth, pollHeight);
                var sizeChanged = pollWidth != _paintedWidth || pollHeight != _paintedHeight;
                var now = DateTimeOffset.UtcNow;
                var pluginStatusDirty = _pluginStatusDirty | RefreshSyntaxUnlocked();
                _pluginStatusDirty = false;
                var startupDue = _startupPage && now - _startupSpinnerAt >= ProgressSpinner.Interval;
                var noticeExpired = _copyNotice is not null && Environment.TickCount64 >= _copyNoticeUntil;
                if (noticeExpired)
                {
                    _copyNotice = null;
                }
                var sidebarTimeDue = _paintedTabs is { } tabs && _log.Layout is { TodoSidebar: true, SessionSidebar: { } options } layout
                    && tabs.Active(layout.SidebarSession, layout.SidebarDetail) == "Session"
                    && options.Visible("Session", "Duration") && now - _lastPaint >= TimeSpan.FromSeconds(1);
                if (BashFrameDue(Environment.TickCount64) || sidebarTimeDue || sizeChanged || startupDue || noticeExpired || ScrollDrag(Environment.TickCount64) || _chrome.SpinnerDue(now) || SideSpinnerDue(now)
                    || _pursuePage is not null && _pursueChrome.SpinnerDue(now))
                {
                    PaintUnlocked(force: true);
                }
                else if (pluginStatusDirty || _log.FadeDue && _menuRow < 0 && _editor is null
                    && _quickPicker is null && !_fullPageOverlay && _pursuePage is null && _resumePicker is null)
                {
                    PaintUnlocked(force: true);
                }

                if (_screen is { IsActive: true }
                    && now - _inputModesAt >= InputModeInterval)
                {
                    _inputModesAt = now;
                    _screen.MaintainInputModes();
                }
            }

            if (tooSmall)
            {
                discardQueued = true;
                await DiscardAvailableKeysAsync(cancellationToken);
                if (wake is { IsCompleted: true })
                {
                    return null;
                }

                await Task.Delay(PollMilliseconds, cancellationToken);
                continue;
            }

            if (discardQueued)
            {
                discardQueued = false;
                await DiscardAvailableKeysAsync(cancellationToken);
            }

            if (!paused && Console.KeyAvailable)
            {
                return await ReadBurstAsync(cancellationToken);
            }

            if (wake is { IsCompleted: true })
            {
                return null;
            }

            await Task.Delay(pollDelay, cancellationToken);
        }
    }

    private async Task DiscardAvailableKeysAsync(CancellationToken cancellationToken)
    {
        if (!Console.KeyAvailable)
        {
            return;
        }

        _ = await ReadBurstAsync(cancellationToken);
        lock (_gate)
        {
            // The keys are ignored. Push would keep an unfinished escape
            // sequence and attach it to the next real key.
            _decoder.Reset();
        }
    }

    private Task<List<ConsoleKeyInfo>> ReadBurstAsync(CancellationToken cancellationToken) =>
        KeyBurst.ReadAsync(
            () => Console.KeyAvailable,
            () => Console.ReadKey(intercept: true),
            token => Task.Delay(EscapeHoldMilliseconds, token),
            cancellationToken);
}
