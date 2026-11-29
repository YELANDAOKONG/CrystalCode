using System.Text;
using CrystalCode.Display.Paint;
using Spectre.Console.Rendering;

namespace CrystalCode.Display.Transcript;

/// <summary>
/// Committed transcript plus one live streaming block.
/// Committed rows are cached by width. A live card keeps finished rows and
/// reflows only its open tail, so scroll and input do not rasterize the block again.
/// </summary>
public sealed class TranscriptLog
{
    private const int IndentColumns = 2;
    private readonly List<TranscriptEntry> _entries = [];
    private readonly StringBuilder _live = new();
    private readonly LivePanelCache _livePanel = new();
    private TranscriptKind? _liveKind;
    private IReadOnlyList<PaintLine> _otherLive = [];
    private TranscriptKind? _otherLiveKind;
    private int _otherLiveWidth;
    private int _otherLiveLength = -1;
    private TerminalText.StreamState _streamState;

    private int _cachedWidth;
    private (int Width, int Rows, int Scroll, int Entries, int LiveLength)? _syntaxViewport;
    private readonly List<PaintLine> _committedLines = [];

    // Row counts parallel to _entries at the cached width. A zero count is a
    // hidden block, so an anchor can skip it and find the same later row.
    private readonly List<int> _entryRows = [];
    private readonly List<ProcessSection?> _entryProcesses = [];
    private readonly List<ProcessSection> _processes = [];
    private readonly HashSet<int> _collapsedProcesses = [];
    private readonly HashSet<int> _autoCollapsedProcesses = [];
    private readonly HashSet<int> _turnProcesses = [];
    private readonly HashSet<int> _processBoundaries = [];
    private ProcessSection? _tailProcess;
    private int _nextEntryId;
    private readonly bool _foldable;
    private TranscriptDisplaySettings _displaySettings = TranscriptDisplaySettings.Default;
    private bool _verboseTools = true;
    private bool _verboseCommands = true;
    private bool _verboseResults = true;
    private bool _verboseCalls = true;
    private bool _verboseApprovals = true;
    private bool _verboseReview = true;
    private bool _verboseThinking = true;

    public TranscriptLog(bool foldable = false)
    {
        _foldable = foldable;
    }

    public bool VerboseTools
    {
        get => _verboseTools;
        set
        {
            if (_verboseTools == value)
            {
                return;
            }

            _verboseTools = value;
            InvalidateCache();
        }
    }

    public bool VerboseCommands
    {
        get => _verboseCommands;
        set
        {
            if (_verboseCommands == value)
            {
                return;
            }

            _verboseCommands = value;
            InvalidateCache();
        }
    }

    public bool VerboseResults
    {
        get => _verboseResults;
        set
        {
            if (_verboseResults == value)
            {
                return;
            }

            _verboseResults = value;
            InvalidateCache();
        }
    }

    public bool VerboseCalls
    {
        get => _verboseCalls;
        set
        {
            if (_verboseCalls == value)
            {
                return;
            }

            _verboseCalls = value;
            InvalidateCache();
        }
    }

    public bool VerboseApprovals
    {
        get => _verboseApprovals;
        set
        {
            if (_verboseApprovals == value)
            {
                return;
            }

            _verboseApprovals = value;
            InvalidateCache();
        }
    }

    public bool VerboseReview
    {
        get => _verboseReview;
        set
        {
            if (_verboseReview == value)
            {
                return;
            }

            _verboseReview = value;
            InvalidateCache();
        }
    }

    public bool VerboseThinking
    {
        get => _verboseThinking;
        set
        {
            if (_verboseThinking == value)
            {
                return;
            }

            _verboseThinking = value;
            InvalidateCache();
        }
    }

    /// <summary>
    /// Inline row text when the alternate screen is off. Null when a verbose
    /// switch hides the row. While result verbose is on, command results stay
    /// and compact when the command switch is off.
    /// </summary>
    public string? InlineText(
        TranscriptKind kind,
        string text,
        string? toolName = null,
        bool review = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (HidesThinking(kind) || HidesApproval(kind, review))
        {
            return null;
        }

        if (HidesCall(kind))
        {
            return null;
        }

        if (kind is not (TranscriptKind.Result or TranscriptKind.Error))
        {
            return text;
        }

        if (!TranscriptResultDisplay.ShouldRender(
            kind,
            toolName,
            _verboseTools,
            _verboseCommands,
            _verboseResults))
        {
            return null;
        }

        var display = TranscriptResultDisplay.Text(
            kind,
            text,
            toolName,
            _verboseTools,
            _verboseCommands);
        return display.Length == 0 ? null : display;
    }

    public void Add(
        TranscriptKind kind,
        string text,
        IRenderable? widget = null,
        string? toolName = null,
        bool review = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        CommitLive();
        text = TerminalText.Sanitize(text);
        if (text.Length == 0 && widget is null)
        {
            return;
        }

        var entry = new TranscriptEntry(kind, text, widget, toolName, review) { Id = _nextEntryId++ };
        _entries.Add(entry);
        if (_cachedWidth > 0)
        {
            AppendCommitted(entry, _cachedWidth);
        }
    }

    /// <summary>
    /// Drops the last committed entry when it has this kind. Live text is
    /// committed first, so a streaming block is not removed by mistake.
    /// </summary>
    public bool RemoveLast(TranscriptKind kind)
    {
        CommitLive();
        if (_entries.Count == 0 || _entries[^1].Kind != kind)
        {
            return false;
        }

        _entries.RemoveAt(_entries.Count - 1);
        InvalidateCache();
        return true;
    }

    /// <summary>
    /// Drops the latest user entry with this text when only notes or errors
    /// were written after it. Model output blocks the removal.
    /// </summary>
    public bool RemoveUserBeforeNotes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        CommitLive();
        text = TerminalText.Sanitize(text);
        for (var index = _entries.Count - 1; index >= 0; index--)
        {
            var entry = _entries[index];
            if (entry.Kind is TranscriptKind.Note or TranscriptKind.Error)
            {
                continue;
            }

            if (entry.Kind != TranscriptKind.User
                || !string.Equals(entry.Text, text, StringComparison.Ordinal))
            {
                return false;
            }

            _entries.RemoveAt(index);
            InvalidateCache();
            return true;
        }

        return false;
    }

    public string AppendLive(TranscriptKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (_liveKind != kind)
        {
            CommitLive();
            _liveKind = kind;
        }

        // Scan the delta only. Clean text is returned unchanged, and a control
        // sequence is removed without rewriting characters already in _live.
        text = TerminalText.SanitizeStream(text, ref _streamState);
        if (text.Length == 0)
        {
            return string.Empty;
        }

        _live.Append(text);
        return text;
    }

    public void CommitLive()
    {
        _streamState.Reset();
        if (_liveKind is null)
        {
            return;
        }

        if (_live.Length > 0)
        {
            var entry = new TranscriptEntry(_liveKind.Value, _live.ToString()) { Id = _nextEntryId++ };
            _entries.Add(entry);
            if (_cachedWidth > 0)
            {
                var ready = ReadyLiveLines(_cachedWidth);
                AppendCommitted(entry, _cachedWidth, ready);
            }
        }

        _live.Clear();
        _liveKind = null;
        _livePanel.Clear();
        ClearOtherLive();
    }

    public void DiscardLive()
    {
        if (_foldable && _liveKind == TranscriptKind.Thinking && _live.Length > 0)
        {
            _collapsedProcesses.Remove(_nextEntryId++);
        }
        _streamState.Reset();
        _live.Clear();
        _liveKind = null;
        _livePanel.Clear();
        ClearOtherLive();
    }

    public void Clear()
    {
        _syntaxViewport = null;
        _entries.Clear();
        _committedLines.Clear();
        _entryRows.Clear();
        _entryProcesses.Clear();
        _processes.Clear();
        _collapsedProcesses.Clear();
        _autoCollapsedProcesses.Clear();
        _turnProcesses.Clear();
        _processBoundaries.Clear();
        _tailProcess = null;
        _nextEntryId = 0;
        _cachedWidth = 0;
        _streamState.Reset();
        _live.Clear();
        _liveKind = null;
        _livePanel.Clear();
        ClearOtherLive();
    }

    /// <summary>Reads host-cached tokens only; the callback must never tokenize or wait for work.</summary>
    public Func<string, string, IReadOnlyList<SyntaxSpan>?>? SyntaxTokens { get; set; }

    /// <summary>Queues optional work for assistant entries intersecting a changed viewport. Must return immediately.</summary>
    public Action<string, string>? SyntaxRequested { get; set; }

    public void InvalidateCache(bool requestSyntax = true)
    {
        _cachedWidth = 0;
        ClearOtherLive();
        if (requestSyntax)
        {
            _syntaxViewport = null;
        }
    }

    public IReadOnlyList<(int Id, int Row)> ProcessHeaders(int width)
    {
        EnsureCommittedLines(width);
        var headers = _processes.Select(section => (section.Id, section.HeaderRow)).ToList();
        if (LiveStartsProcess())
        {
            headers.Add((LiveProcessId(), _committedLines.Count));
        }

        return headers;
    }

    public void BreakProcess()
    {
        CommitLive();
        _processBoundaries.Add(_nextEntryId);
        _tailProcess = null;
    }

    public void BeginProcessTurn()
    {
        if (_displaySettings.ReopenOnNewReply)
        {
            foreach (var id in _autoCollapsedProcesses)
            {
                _collapsedProcesses.Remove(id);
            }

            _autoCollapsedProcesses.Clear();
        }

        _turnProcesses.Clear();
        InvalidateCache();
    }

    public TranscriptDisplaySettings DisplaySettings => _displaySettings;

    public void CompleteProcessTurn()
    {
        foreach (var section in _processes.Where(section => _turnProcesses.Contains(section.Id)))
        {
            if (Mode(section) == AutoFoldMode.CollapseWhenDone)
            {
                CollapseAutomatically(section.Id);
            }
        }

        _turnProcesses.Clear();
        InvalidateCache();
    }

    public void CollapseCompletedHistory(int width)
    {
        EnsureCommittedLines(width);
        foreach (var section in _processes)
        {
            if (Mode(section) == AutoFoldMode.CollapseWhenDone)
            {
                CollapseAutomatically(section.Id);
            }
        }

        InvalidateCache();
    }

    public void SetDisplaySettings(TranscriptDisplaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _displaySettings = settings;
        InvalidateCache();
    }

    public void ToggleProcess(int id)
    {
        _autoCollapsedProcesses.Remove(id);
        if (!_collapsedProcesses.Add(id))
        {
            _collapsedProcesses.Remove(id);
        }

        InvalidateCache();
    }

    public IReadOnlyList<PaintLine> Viewport(int width, int rows, int scrollBack, int? selectedProcess = null)
    {
        EnsureCommittedLines(width);
        var live = LiveLines(width);
        var total = _committedLines.Count + live.Count;
        var maxScroll = Math.Max(0, total - rows);
        var back = Math.Clamp(scrollBack, 0, maxScroll);
        var take = Math.Min(rows, total);
        var start = Math.Max(0, total - take - back);
        RequestVisibleSyntax(width, rows, back, start, total);
        var visible = new List<PaintLine>(Math.Max(rows, 0));
        var pad = rows - Math.Min(rows, total - start);
        for (var i = 0; i < pad; i++)
        {
            visible.Add(PaintLine.Blank);
        }

        var end = Math.Min(total, start + rows - pad);
        var selectedRow = selectedProcess is { } id
            ? _processes.Find(section => section.Id == id)?.HeaderRow
            : null;
        if (selectedProcess is { } liveId && LiveStartsProcess() && liveId == LiveProcessId())
        {
            selectedRow = _committedLines.Count;
        }
        for (var i = start; i < end; i++)
        {
            var line = LineAt(i, live);
            visible.Add(i == selectedRow
                ? PaintLine.Colored($"reverse {Theme.Accent}", line.Plain + new string(' ', width - TextWidth.Measure(line.Plain)))
                : line);
        }

        return visible;
    }

    /// <summary>Committed rows plus the live block at this width.</summary>
    public int RowCount(int width)
    {
        EnsureCommittedLines(width);
        return _committedLines.Count + LiveLines(width).Count;
    }

    public int ClampScroll(int width, int rows, int scrollBack)
    {
        EnsureCommittedLines(width);
        var count = _committedLines.Count + LiveLines(width).Count;
        return Math.Clamp(scrollBack, 0, Math.Max(0, count - rows));
    }

    /// <summary>
    /// The committed row at this content index. A live tail is marked with the
    /// entry index it will occupy once committed.
    /// </summary>
    internal ScrollMark MarkAt(int width, int contentRow)
    {
        EnsureCommittedLines(width);
        var live = LiveLines(width);
        var committed = _committedLines.Count;
        var total = committed + live.Count;
        if (total == 0)
        {
            return new ScrollMark(0, 0);
        }

        var row = Math.Clamp(contentRow, 0, total - 1);
        if (row >= committed)
        {
            return new ScrollMark(_entries.Count, row - committed);
        }

        var index = 0;
        for (var i = 0; i < _entryRows.Count; i++)
        {
            var rows = _entryRows[i];
            if (rows == 0)
            {
                continue;
            }

            if (row < index + rows)
            {
                return new ScrollMark(i, row - index);
            }

            index += rows;
        }

        return new ScrollMark(_entries.Count, 0);
    }

    /// <summary>
    /// Where the marked row sits after later output or an earlier block
    /// changed height. A hidden entry resolves to the next visible row.
    /// </summary>
    internal int RowOf(int width, ScrollMark mark)
    {
        EnsureCommittedLines(width);
        var live = LiveLines(width);
        var committed = _committedLines.Count;
        var total = committed + live.Count;
        if (total == 0)
        {
            return 0;
        }

        var last = total - 1;
        if (mark.EntryIndex == _entries.Count && live.Count > 0)
        {
            return committed + Math.Clamp(mark.Line, 0, live.Count - 1);
        }

        if (mark.EntryIndex == _entries.Count && _tailProcess is { HeaderRow: >= 0 } tail && HidesLiveProcess())
        {
            return tail.HeaderRow;
        }

        if ((uint)mark.EntryIndex >= (uint)_entryRows.Count)
        {
            return last;
        }

        var entryRows = _entryRows[mark.EntryIndex];
        if (entryRows == 0)
        {
            if (_entryProcesses[mark.EntryIndex] is { HeaderRow: >= 0 } section)
            {
                return section.HeaderRow;
            }

            return NextContentRow(mark.EntryIndex, total);
        }

        return EntryStart(mark.EntryIndex) + Math.Clamp(mark.Line, 0, entryRows - 1);
    }

    public IReadOnlyList<PaintLine> BuildLines(int width)
    {
        EnsureCommittedLines(width);
        var live = LiveLines(width);
        if (live.Count == 0)
        {
            return _committedLines;
        }

        var combined = new List<PaintLine>(_committedLines.Count + live.Count);
        combined.AddRange(_committedLines);
        combined.AddRange(live);
        return combined;
    }

    private PaintLine LineAt(int index, IReadOnlyList<PaintLine> live) =>
        index < _committedLines.Count
            ? _committedLines[index]
            : live[index - _committedLines.Count];

    private IReadOnlyList<PaintLine> LiveLines(int width)
    {
        if (LiveStartsProcess())
        {
            var collapsed = HidesLiveProcess();
            var header = ProcessSection.Header(width, collapsed, thinking: 1);
            return collapsed ? [header] : [header, .. LiveBodyLines(width)];
        }

        return HidesLiveProcess() ? [] : LiveBodyLines(width);
    }

    private IReadOnlyList<PaintLine> LiveBodyLines(int width)
    {
        if (_liveKind is null || _live.Length == 0 || HidesThinking(_liveKind.Value))
        {
            return [];
        }

        if (PanelLines.Supports(_liveKind.Value))
        {
            return _livePanel.Update(_liveKind.Value, _live, width);
        }

        if (_otherLiveKind == _liveKind
            && _otherLiveWidth == width
            && _otherLiveLength == _live.Length)
        {
            return _otherLive;
        }

        var entry = new TranscriptEntry(_liveKind.Value, _live.ToString());
        _otherLive = RenderEntry(entry, width);
        _otherLiveKind = _liveKind;
        _otherLiveWidth = width;
        _otherLiveLength = _live.Length;
        return _otherLive;
    }

    private bool LiveStartsProcess() => _foldable && _liveKind == TranscriptKind.Thinking
        && _live.Length > 0 && _verboseThinking && (_tailProcess?.HeaderRow ?? -1) < 0;

    private int LiveProcessId() => _tailProcess?.Id ?? _nextEntryId;

    private bool HidesLiveProcess() => _foldable && _liveKind == TranscriptKind.Thinking
        && _collapsedProcesses.Contains(LiveProcessId());

    private IReadOnlyList<PaintLine>? ReadyLiveLines(int width)
    {
        if (_liveKind is null || _live.Length == 0 || HidesThinking(_liveKind.Value))
        {
            return null;
        }

        if (PanelLines.Supports(_liveKind.Value))
        {
            return _livePanel.LinesIfReady(_liveKind.Value, _live.Length, width);
        }

        if (_otherLiveKind == _liveKind
            && _otherLiveWidth == width
            && _otherLiveLength == _live.Length)
        {
            return _otherLive;
        }

        return null;
    }

    private void ClearOtherLive()
    {
        _otherLive = [];
        _otherLiveKind = null;
        _otherLiveWidth = 0;
        _otherLiveLength = -1;
    }

    private void AppendCommitted(TranscriptEntry entry, int width, IReadOnlyList<PaintLine>? ready = null)
    {
        if (_processBoundaries.Contains(entry.Id))
        {
            _tailProcess = null;
        }

        if (_foldable && entry.Kind is (TranscriptKind.Thinking or TranscriptKind.Tool or TranscriptKind.Result))
        {
            AppendProcessEntry(entry, width, ready);
            return;
        }

        _tailProcess = null;
        _entryProcesses.Add(null);
        var lines = ready ?? RenderEntry(entry, width);
        _committedLines.AddRange(lines);
        _entryRows.Add(lines.Count);
    }

    private void AppendProcessEntry(TranscriptEntry entry, int width, IReadOnlyList<PaintLine>? ready)
    {
        var section = _tailProcess ??= new ProcessSection(entry.Id);
        _entryProcesses.Add(section);
        if (InlineText(entry.Kind, entry.Text, entry.ToolName) is null)
        {
            _entryRows.Add(0);
            return;
        }

        var headerRows = 0;
        if (section.HeaderRow < 0)
        {
            section.HeaderRow = _committedLines.Count;
            _processes.Add(section);
            _committedLines.Add(PaintLine.Blank);
            headerRows = 1;
        }

        section.Count(entry.Kind);
        _turnProcesses.Add(section.Id);
        var mode = Mode(section);
        if (mode == AutoFoldMode.KeepLatest)
        {
            foreach (var previous in _processes.Where(previous => previous.Id != section.Id && SameCategory(previous, section)))
            {
                CollapseAutomatically(previous.Id);
            }
        }

        var collapsed = _collapsedProcesses.Contains(section.Id);
        _committedLines[section.HeaderRow] = section.Header(width, collapsed);
        var lines = collapsed ? [] : ready ?? RenderEntry(entry, width);
        _committedLines.AddRange(lines);
        _entryRows.Add(headerRows + lines.Count);
    }

    private AutoFoldMode Mode(ProcessSection section) =>
        section.HasThinking && section.HasTools
            ? _displaySettings.Process
            : section.HasThinking
                ? _displaySettings.Thinking
                : _displaySettings.ToolCalls;

    private static bool SameCategory(ProcessSection first, ProcessSection second) =>
        first.HasThinking == second.HasThinking && first.HasTools == second.HasTools;

    private void CollapseAutomatically(int id)
    {
        _collapsedProcesses.Add(id);
        _autoCollapsedProcesses.Add(id);
        var section = _processes.Find(candidate => candidate.Id == id);
        if (section is { HeaderRow: >= 0 } && _cachedWidth > 0)
        {
            _committedLines[section.HeaderRow] = section.Header(_cachedWidth, collapsed: true);
        }
    }

    private int EntryStart(int entryIndex)
    {
        var index = 0;
        var limit = Math.Min(entryIndex, _entryRows.Count);
        for (var i = 0; i < limit; i++)
        {
            index += _entryRows[i];
        }

        return index;
    }

    private int NextContentRow(int entryIndex, int total)
    {
        for (var i = entryIndex; i < _entryRows.Count; i++)
        {
            if (_entryRows[i] > 0)
            {
                return EntryStart(i);
            }
        }

        return Math.Max(0, total - 1);
    }

    private void EnsureCommittedLines(int width)
    {
        if (_cachedWidth == width && _entryRows.Count == _entries.Count)
        {
            return;
        }

        _cachedWidth = width;
        _committedLines.Clear();
        _entryRows.Clear();
        _entryProcesses.Clear();
        _processes.Clear();
        _tailProcess = null;
        for (var i = 0; i < _entries.Count; i++)
        {
            AppendCommitted(_entries[i], width);
        }

        if (_processBoundaries.Contains(_nextEntryId))
        {
            _tailProcess = null;
        }
    }

    private void RequestVisibleSyntax(int width, int rows, int back, int start, int total)
    {
        var viewport = (width, rows, back, _entries.Count, _live.Length);
        if (SyntaxRequested is null || _syntaxViewport == viewport)
        {
            return;
        }

        _syntaxViewport = viewport;
        var offset = 0;
        for (var index = 0; index < _entries.Count; index++)
        {
            var end = offset + _entryRows[index];
            if (end > start && offset < start + rows && _entries[index].Kind == TranscriptKind.Assistant)
            {
                RequestEntrySyntax(_entries[index].Text, width);
            }

            offset = end;
        }

        if (_liveKind == TranscriptKind.Assistant && total > offset && offset < start + rows)
        {
            RequestEntrySyntax(_live.ToString(), width);
        }
    }

    private void RequestEntrySyntax(string text, int width)
    {
        // Reuse fence parsing so scheduling and painting select exactly the same aliases and bodies.
        _ = MarkdownRenderer.Render(text, width, (language, code) =>
        {
            SyntaxRequested!(language, code);
            return null;
        });
    }

    private IReadOnlyList<PaintLine> RenderEntry(
        TranscriptEntry entry,
        int width)
    {
        var bodyWidth = Math.Max(width - IndentColumns, 1);
        var indent = new string(' ', IndentColumns);
        var lines = new List<PaintLine>();

        if (HidesApproval(entry.Kind, entry.Review))
        {
            return lines;
        }

        if (HidesThinking(entry.Kind))
        {
            return lines;
        }

        if (HidesCall(entry.Kind))
        {
            return lines;
        }

        if (entry.Widget is not null)
        {
            lines.AddRange(WidgetPaint.Lines(entry.Widget, width));
            return lines;
        }

        if (entry.Kind == TranscriptKind.Assistant)
        {
            lines.AddRange(MarkdownRenderer.Render(entry.Text, width, SyntaxTokens));
            return lines;
        }

        if (entry.Kind is TranscriptKind.Result or TranscriptKind.Error)
        {
            var displayText = InlineText(entry.Kind, entry.Text, entry.ToolName);
            if (displayText is null)
            {
                return lines;
            }

            if (entry.Kind == TranscriptKind.Error)
            {
                return PanelLines.Create(entry.Kind, displayText, width);
            }

            var resultCard = TranscriptCard.TryCreate(entry.Kind, displayText);
            if (resultCard is not null)
            {
                lines.AddRange(WidgetPaint.Lines(resultCard, width));
                return lines;
            }
        }

        var panel = PanelLines.TryCreate(entry.Kind, entry.Text, width);
        if (panel is not null)
        {
            return panel;
        }

        var color = ColorFor(entry.Kind);
        foreach (var wrapped in TextWidth.Wrap(entry.Text, bodyWidth))
        {
            var plain = indent + wrapped;
            if (TextWidth.Measure(plain) > width)
            {
                plain = TextWidth.Truncate(plain, width);
            }

            lines.Add(PaintLine.Colored(color, plain));
        }

        return lines;
    }

    private bool HidesThinking(TranscriptKind kind) =>
        kind == TranscriptKind.Thinking && !_verboseThinking;

    private bool HidesCall(TranscriptKind kind) =>
        kind == TranscriptKind.Tool && !_verboseCalls;

    private bool HidesApproval(TranscriptKind kind, bool review)
    {
        if (kind != TranscriptKind.Approval)
        {
            return false;
        }

        return review ? !_verboseReview : !_verboseApprovals;
    }

    private static string ColorFor(TranscriptKind kind) =>
        kind switch
        {
            TranscriptKind.User => Theme.User,
            TranscriptKind.Assistant => Theme.User,
            TranscriptKind.Thinking => Theme.Thinking,
            TranscriptKind.Tool => Theme.Tool,
            TranscriptKind.Result => Theme.Ok,
            TranscriptKind.Note => Theme.Chrome,
            TranscriptKind.Error => Theme.Fail,
            TranscriptKind.Approval => Theme.Review,
            TranscriptKind.Summary => Theme.User,
            _ => Theme.Chrome
        };

    private sealed class ProcessSection(int id)
    {
        private int _thinking;
        private int _calls;
        private int _results;

        public int Id { get; } = id;
        public int HeaderRow { get; set; } = -1;
        public bool HasThinking => _thinking > 0;
        public bool HasTools => _calls > 0 || _results > 0;

        public void Count(TranscriptKind kind)
        {
            switch (kind)
            {
                case TranscriptKind.Thinking:
                    _thinking++;
                    break;
                case TranscriptKind.Tool:
                    _calls++;
                    break;
                case TranscriptKind.Result:
                    _results++;
                    break;
                default:
                    break;
            }
        }

        public PaintLine Header(int width, bool collapsed) => Header(width, collapsed, _thinking, _calls, _results);

        public static PaintLine Header(int width, bool collapsed, int thinking, int calls = 0, int results = 0)
        {
            var marker = collapsed ? '>' : 'v';
            var text = $"  {marker} Process";
            if (thinking > 0)
            {
                text += $" · {thinking} Thinking {(thinking == 1 ? "block" : "blocks")}";
            }

            if (calls > 0)
            {
                text += $" · {calls} Tool {(calls == 1 ? "call" : "calls")}";
            }
            else if (results > 0)
            {
                text += $" · {results} Tool {(results == 1 ? "result" : "results")}";
            }

            return PaintLine.Colored(Theme.Chrome, text).Fit(width);
        }
    }
}
