using System.Reflection;

using Spectre.Console;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;

using CrystalCode.Display.Composer;
using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Tools.Shell;

using Xunit;
using CrystalCode.Terminal;

namespace CrystalCode.Tests.Terminal;

public sealed class SessionRendererTests
{
    [Fact]
    public void PursueChanged_UpdatesConfiguredStatusItemsAndClearsOnHistoryReplay()
    {
        using var renderer = new SessionRenderer();
        var projection = new SessionProjection(renderer);
        var settings = new StatusLineSettings(
            true, ["pursue-status", "pursue-checks", "pursue-continuations"]);
        renderer.SetStatusLine(
            settings.Enabled, settings.Fields, [], ["pursue-continuations"], settings.TitleCase);
        var chrome = Assert.IsType<ShellChrome>(typeof(SessionRenderer)
            .GetField("_chrome", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer));
        var working = PursueState.Start("Private objective");

        Assert.True(string.IsNullOrWhiteSpace(chrome.StatusLine(120).Plain));

        projection.OnEvent(new PursueChanged(working));
        Assert.Equal(
            "  Pursue Working  ·  Pursue Checks 0  ·  Pursue Continuations 0",
            chrome.StatusLine(120).Plain);

        var waiting = working.Active(PursuePhase.Waiting) with { Checks = 1200, Continuations = 1 };
        projection.OnEvent(new PursueChanged(waiting));
        Assert.Equal("  Pursue Waiting  ·  Pursue Checks 1,200", chrome.StatusLine(42).Plain);

        projection.OnEvent(new PursueChanged(waiting.Stopped(PursueStatus.Blocked, "blocked", "Private reason")));
        Assert.Equal(
            "  Pursue Blocked  ·  Pursue Checks 1,200  ·  Pursue Continuations 1",
            chrome.StatusLine(120).Plain);

        projection.OnEvent(new HistoryReplayed([]));
        Assert.True(string.IsNullOrWhiteSpace(chrome.StatusLine(120).Plain));
    }

    [Fact]
    public void WriteHeader_SetsSelectedContextWindowChrome()
    {
        var renderer = new SessionRenderer();

        renderer.WriteHeader(
            "deepseek-v4-flash",
            "/workspace",
            planMode: false,
            ApprovalMode.Default,
            contextWindow: 272_000);

        Assert.Equal(272_000, renderer.ContextWindow);
        Assert.Equal("Context 272K", renderer.ChromeContextWindow);
    }

    [Fact]
    public async Task RestoreRecalledMessage_FillsAnEmptyComposerAndKeepsADraft()
    {
        var renderer = new SessionRenderer();
        Assert.True(renderer.CanRecallIntoComposer);

        renderer.WriteUser("oops");
        var image = new SessionAttachmentPart(ResourceKind.Image, 2);
        var content = new SessionContent([new SessionTextPart("see "), image]);
        renderer.RestoreRecalledMessage(content);
        Assert.Contains("[Image #2]", renderer.ProjectComposer(80, 8).Lines[0].Plain, StringComparison.Ordinal);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        Assert.Equal(content.Parts.AsEnumerable(), submitted!.Parts.AsEnumerable());

        renderer.SeedComposer("draft");
        Assert.False(renderer.CanRecallIntoComposer);
        renderer.WriteUser("other");
        renderer.WriteNote("status");
        renderer.RestoreRecalledMessage(SessionContent.Literal("other"));
        var draft = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        Assert.Equal("other\n\ndraft", draft?.Text);
    }

    [Fact]
    public void CacheUsageChanged_UpdatesConfiguredStatusFields()
    {
        using var renderer = new SessionRenderer();
        var projection = new SessionProjection(renderer);
        renderer.SetStatusLine(true,
            ["session-cache-input", "session-cache-hit-rate", "session-cache-read", "session-cache-write", "session-cache-miss", "session-cache-miss-rate"],
            [], [], titleCase: false);

        projection.OnEvent(new CacheUsageChanged(new SessionCacheUsage
        {
            InputTokens = 120,
            ReadTokens = 80,
            WriteTokens = 20,
            MissTokens = 30,
            ComparableInputTokens = 100,
            ComparableReadTokens = 80
        }));

        var chrome = Assert.IsType<ShellChrome>(typeof(SessionRenderer)
            .GetField("_chrome", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer));
        var line = chrome.StatusLine(180).Plain;
        Assert.Contains("120 Cache Input", line, StringComparison.Ordinal);
        Assert.Contains("Cache Hit 80.0%", line, StringComparison.Ordinal);
        Assert.Contains("80 Cache Read", line, StringComparison.Ordinal);
        Assert.Contains("20 Cache Write", line, StringComparison.Ordinal);
        Assert.Contains("30 Cache Miss Tokens", line, StringComparison.Ordinal);
        Assert.Contains("Cache Miss Rate 20.0%", line, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusLine_ProjectsLiveDiagnosticsAndClearsTransientValues()
    {
        using var renderer = new SessionRenderer();
        var projection = new SessionProjection(renderer);
        renderer.SetStatusLine(true, ["token-estimator", "streaming-token-estimate", "context-compaction-headroom",
            "request-cache-hit-rate", "turn-model-budget", "turn-tool-budget", "todo-progress", "bash-running",
            "attachment-upload-reuse", "request-first-token", "request-output-rate"], [], [], titleCase: false);
        var chrome = Assert.IsType<ShellChrome>(typeof(SessionRenderer)
            .GetField("_chrome", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer));
        projection.OnEvent(new SessionStarted(new("model", "/workspace", false, ApprovalMode.Default, "", "", 200_000)
        {
            TokenEstimator = "classic",
            TokenEstimatorFallback = true,
            CompactionLimit = 150_000,
            Metrics = new() { FirstTokenTicks = TimeSpan.FromSeconds(1.25).Ticks, RequestTicks = TimeSpan.FromSeconds(2).Ticks, OutputTokens = 84 }
        }));
        projection.OnEvent(new ContextEstimated(138_000));
        projection.OnEvent(new CacheUsageChanged(new())
        {
            LastMainRequest = new() { ComparableInputTokens = 138_000, ComparableReadTokens = 0 }
        });
        projection.OnEvent(new TurnStarted());
        projection.OnEvent(new TurnBudgetChanged((2, 12), (3, 30)));
        projection.OnEvent(new StreamReceived(new ChatTextDelta(0, 0, ChatRole.Assistant, "test")) { EstimatedTokens = 4 });
        renderer.SetTodos([new("x", "First"), new(" ", "Second")]);
        projection.OnEvent(new AttachmentUploadsChanged(0, 2));
        var task = new BackgroundTaskSnapshot("task_1", "test", "/workspace", BackgroundTaskStatus.Running,
            null, DateTimeOffset.UtcNow, null, 0, 0);
        projection.OnEvent(new BackgroundTaskChanged(task, ""));
        projection.OnEvent(new BackgroundTaskChanged(task, "more output"));

        var line = chrome.StatusLine(300).Plain;
        Assert.Contains("Est classic (fallback)", line);
        Assert.Contains("~4", line);
        Assert.Contains("Compact in ~12K", line);
        Assert.Contains("Last Cache Hit 0.0%", line);
        Assert.Contains("Calls 2/12", line);
        Assert.Contains("Tools 3/30", line);
        Assert.Contains("Todo 1/2", line);
        Assert.Contains("Bash 1 Running", line);
        Assert.Contains("Uploads Reused 0/2", line);
        Assert.Contains("First Token 1.25s", line);
        Assert.Contains("42 tok/s", line);

        projection.OnEvent(new TurnBudgetChanged(null, null));
        projection.OnEvent(new ModelRoundClosed());
        projection.OnEvent(new ModelRoundStarted());
        projection.OnEvent(new BackgroundTaskChanged(task with { Status = BackgroundTaskStatus.Exited }, ""));
        projection.OnEvent(new UsageChanged(new TokenUsage(150_000, 1), null, 200_000, false));
        line = chrome.StatusLine(300).Plain;
        Assert.Contains("Compact in 0", line);
        Assert.DoesNotContain("Calls", line);
        Assert.DoesNotContain("Uploads", line);
        Assert.DoesNotContain("Bash", line);
        Assert.DoesNotContain("~4 Tokens", line);
    }

    [Fact]
    public void SetChrome_UpdatesContextWindowOnlyWhenProvided()
    {
        var renderer = new SessionRenderer();
        renderer.WriteHeader(
            "deepseek-v4-flash",
            "/workspace",
            planMode: false,
            ApprovalMode.Default,
            contextWindow: 272_000);

        renderer.SetChrome(planMode: false, ApprovalMode.Default);
        Assert.Equal(272_000, renderer.ContextWindow);

        renderer.SetChrome(planMode: false, ApprovalMode.Default, contextWindow: 1_000_000);
        Assert.Equal(1_000_000, renderer.ContextWindow);
        Assert.Equal("Context 1M", renderer.ChromeContextWindow);
    }

    [Fact]
    public void WriteStatus_UpdatesContextWindowChromeAndProperty()
    {
        var renderer = new SessionRenderer();
        renderer.WriteHeader(
            "deepseek-v4-flash",
            "/workspace",
            planMode: false,
            ApprovalMode.Default,
            contextWindow: 1_000_000);

        renderer.WriteStatus(Status(128_000), full: false);

        Assert.Equal(128_000, renderer.ContextWindow);
        Assert.Equal("Context 128K", renderer.ChromeContextWindow);
    }

    private static SessionStatus Status(int contextWindow) =>
        new(
            "session-1",
            DateTimeOffset.UnixEpoch,
            "/workspace",
            false,
            ApprovalMode.Default,
            "Think Off",
            "default",
            "openai",
            "gpt-5",
            contextWindow,
            null,
            0,
            0,
            0,
            0,
            0,
            true,
            true,
            false,
            true,
            true,
            5,
            8,
            2,
            null);

    [Fact]
    public void SetChrome_UpdatesWorkspaceRoot()
    {
        var renderer = new SessionRenderer();
        renderer.WriteHeader("deepseek-v4-flash", "/old/workspace", planMode: false, ApprovalMode.Default);

        renderer.SetChrome(
            planMode: false,
            ApprovalMode.Default,
            workspaceRoot: "/new/workspace");

        Assert.Equal("/new/workspace", renderer.ChromeWorkspaceRoot);
    }

    [Fact]
    public void OnStreamEvent_EstimatesTokensWhenEnabled()
    {
        var renderer = new SessionRenderer { ShowEstimatedTokens = true };

        renderer.OnStreamEvent(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "abcdefgh"), estimatedTokens: 7);

        Assert.Equal("~7 Tokens", renderer.ChromeTokenEstimate);
    }

    [Fact]
    public void OnStreamEvent_OmitsTokenEstimateWhenDisabled()
    {
        var renderer = new SessionRenderer();

        renderer.OnStreamEvent(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "abcdefgh"), estimatedTokens: 7);

        Assert.Equal(string.Empty, renderer.ChromeTokenEstimate);
    }

    [Fact]
    public void ShowEstimatedTokens_ClearsEstimateWhenTurnedOff()
    {
        var renderer = new SessionRenderer { ShowEstimatedTokens = true };
        renderer.OnStreamEvent(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "abcdefgh"), estimatedTokens: 7);

        renderer.ShowEstimatedTokens = false;

        Assert.Equal(string.Empty, renderer.ChromeTokenEstimate);
    }

    [Fact]
    public void TryClearComposer_ClearsTextThenReturnsFalse()
    {
        var renderer = new SessionRenderer();
        renderer.SeedComposer("draft");

        Assert.True(renderer.TryClearComposer());
        Assert.False(renderer.TryClearComposer());
    }

    [Fact]
    public void TryClearComposer_IsFalseWhenEmpty()
    {
        var renderer = new SessionRenderer();

        Assert.False(renderer.TryClearComposer());
    }

    [Fact]
    public void TryClearComposer_NotifiesHostToDiscardDraftAttachments()
    {
        var renderer = new SessionRenderer();
        renderer.InsertAttachment(new SessionAttachmentPart(ResourceKind.Image, 1));
        SessionContent? edited = null;
        renderer.OnComposerEdited = content => edited = content;

        Assert.False(renderer.CanRecallIntoComposer);
        Assert.True(renderer.TryClearComposer());

        Assert.Empty(edited!.Parts);
    }

    [Fact]
    public void TryReadKeyScroll_PlainArrowReservedForQuestionSelection()
    {
        var up = new InputKey(ConsoleKey.UpArrow, '\0', ConsoleModifiers.None);

        Assert.False(SessionRenderer.TryReadKeyScroll(
            up,
            scrollPlainArrows: false,
            pageRows: 10,
            out _));
        Assert.True(SessionRenderer.TryReadKeyScroll(
            up,
            scrollPlainArrows: true,
            pageRows: 10,
            out _));
    }

    [Fact]
    public void OnRetry_SetsRetryCaptionAndKeepsLastUsage()
    {
        var renderer = new SessionRenderer { ContextWindow = 1000 };
        renderer.ShowLiveUsage(new TokenUsage(100, 20), null);

        renderer.OnRetry(new SessionRetryAttempt(2, "slow down", TimeSpan.FromSeconds(8)));

        Assert.StartsWith("Retrying In ", renderer.ChromeProgress, StringComparison.Ordinal);
        Assert.Contains("(Attempt 2)", renderer.ChromeProgress, StringComparison.Ordinal);
        Assert.Equal(100, renderer.LastUsage?.InputTokenCount);
        Assert.Equal(20, renderer.LastUsage?.OutputTokenCount);
    }

    [Fact]
    public void WriteTurnFooter_ClearsRetryCountdownWhenInterrupted()
    {
        var renderer = new SessionRenderer();
        renderer.BeginTurn();
        renderer.OnRetry(new SessionRetryAttempt(1, "rate limit", TimeSpan.FromSeconds(30)));

        renderer.WriteTurnFooter(
            new TurnResult(TurnStopReason.Interrupted, 1, 0, null, []),
            usage: null,
            cumulativeUsage: null,
            contextWindow: 0);

        Assert.Equal(string.Empty, renderer.ChromeProgress);
    }

    [Fact]
    public void ShowLiveUsage_RefreshesContextAndCumulativeCounts()
    {
        var renderer = new SessionRenderer { ContextWindow = 1_000 };
        renderer.ShowUsage(
            new TokenUsage(100, 20),
            new TokenUsage(12_900, 800));
        renderer.BeginTurn();

        renderer.ShowLiveUsage(new TokenUsage(200, 50), new TokenUsage(13_200, 870));

        Assert.Equal("CTX 25.0%  ·  13.2k IN / 870 OUT", renderer.ChromeUsage);
        Assert.Equal("14.1k Total", renderer.ChromeUsageTotal);
    }

    [Fact]
    public void ShowLiveUsage_KeepsCumulativeCountsWhenTheyAreUnchanged()
    {
        var renderer = new SessionRenderer { ContextWindow = 1_000 };
        renderer.ShowUsage(
            new TokenUsage(100, 20),
            new TokenUsage(12_900, 800));

        renderer.ShowLiveUsage(new TokenUsage(200, 50), new TokenUsage(12_900, 800));

        Assert.Equal("CTX 25.0%  ·  12.9k IN / 800 OUT", renderer.ChromeUsage);
        Assert.Equal("13.7k Total", renderer.ChromeUsageTotal);
    }

    [Fact]
    public async Task PumpUntilAsync_ReturnsWhenWakeCompletes()
    {
        var renderer = new SessionRenderer();

        await renderer.PumpUntilAsync(
            Task.CompletedTask,
            onSubmit: null,
            planMode: false,
            cycleMode: static _ => false,
            CancellationToken.None);
    }

    [Fact]
    public async Task DispatchBurstAsync_PastesImageBeforeSubmittingSameBurst()
    {
        var renderer = new SessionRenderer();
        renderer.SeedComposer("describe ");
        renderer.PasteAttachmentsAsync = static _ => Task.FromResult<IReadOnlyList<SessionAttachmentPart>>([new(ResourceKind.Image, 7)]);

        var submitted = await renderer.DispatchBurstAsync(
            [
                new ConsoleKeyInfo('\u0016', ConsoleKey.V, false, false, true),
                new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)
            ],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Collection(submitted!.Parts,
            part => Assert.Equal(new SessionTextPart("describe "), part),
            part => Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 7), part));
    }

    [Fact]
    public async Task DispatchBurstAsync_KeepsTextAfterImageInSameBurst()
    {
        var renderer = new SessionRenderer();
        renderer.PasteAttachmentsAsync = static _ => Task.FromResult<IReadOnlyList<SessionAttachmentPart>>([new(ResourceKind.Image, 7)]);

        var submitted = await renderer.DispatchBurstAsync(
            [
                new ConsoleKeyInfo('\u0016', ConsoleKey.V, false, false, true),
                new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false),
                new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)
            ],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Collection(submitted!.Parts,
            part => Assert.Equal(new SessionAttachmentPart(ResourceKind.Image, 7), part),
            part => Assert.Equal(new SessionTextPart("x"), part));
    }

    [Fact]
    public async Task DispatchBurstAsync_WheelDoesNotRecallPromptHistory()
    {
        var renderer = new SessionRenderer();
        renderer.SeedPromptHistory(["previous prompt"]);

        var wheel = "\u001b[<64;12;8M".Select(
            ch => new ConsoleKeyInfo(ch, default, false, false, false)).ToArray();
        var wheelSubmission = await renderer.DispatchBurstAsync(
            wheel,
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(wheelSubmission);
        Assert.Equal(string.Empty, submitted?.Text);
    }

    [Fact]
    public async Task DispatchBurstAsync_UpArrowStillRecallsPromptHistory()
    {
        var renderer = new SessionRenderer();
        renderer.SeedPromptHistory(["previous prompt"]);

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Equal("previous prompt", submitted?.Text);
    }

    [Fact]
    public async Task DispatchBurstAsync_HistoryUpContinuesPastSlashCommand()
    {
        var renderer = new SessionRenderer();
        renderer.SetSlashCommands(
        [
            new SlashOption("status", "Show status", ["status"]),
            new SlashOption("help", "Help", ["help"])
        ]);
        renderer.SeedPromptHistory(["older", "/status"]);

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Equal("older", submitted?.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchBurstAsync_TabCyclesForwardOrBackward(bool shift)
    {
        using var renderer = new SessionRenderer();
        var directions = new List<bool>();

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\t', ConsoleKey.Tab, shift, false, false)],
            CycleMode,
            CancellationToken.None,
            checkSize: false);

        Assert.Equal(shift, Assert.Single(directions));

        bool CycleMode(bool backward)
        {
            directions.Add(backward);
            return false;
        }
    }

    [Fact]
    public async Task DispatchBurstAsync_TabCompletesCommandsAndShiftTabStillCyclesBackward()
    {
        using var renderer = new SessionRenderer();
        renderer.SetSlashCommands([new SlashOption("status", "Show status", ["status"])]);
        renderer.SeedComposer("/st");
        string? edited = null;
        renderer.OnComposerEdited = content => edited = content.Text;
        var directions = new List<bool>();

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\t', ConsoleKey.Tab, true, false, false)],
            CycleMode,
            CancellationToken.None,
            checkSize: false);
        Assert.Null(edited);

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false)],
            CycleMode,
            CancellationToken.None,
            checkSize: false);

        Assert.True(Assert.Single(directions));
        Assert.Equal("/status ", edited);

        bool CycleMode(bool backward)
        {
            directions.Add(backward);
            return false;
        }
    }

    [Fact]
    public async Task DispatchBurstAsync_TypedSlashStillUsesPickerArrows()
    {
        var renderer = new SessionRenderer();
        renderer.SetSlashCommands(
        [
            new SlashOption("status", "Show status", ["status"])
        ]);
        renderer.SeedPromptHistory(["older"]);
        renderer.SeedComposer("/");

        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var accepted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(accepted);
        Assert.Equal("/status ", submitted?.Text);
    }

    [Fact]
    public async Task DispatchBurstAsync_StatsPageIgnoresComposerInputUntilClosed()
    {
        var renderer = new SessionRenderer();
        renderer.SeedComposer("draft");
        renderer.ShowStatsPage(new Markup("Stats"));
        Assert.True(renderer.OverlayVisible);

        var typed = await renderer.DispatchBurstAsync(
            [
                new ConsoleKeyInfo('h', ConsoleKey.H, false, false, false),
                new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)
            ],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var closed = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('q', ConsoleKey.Q, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(typed);
        Assert.Null(closed);
        Assert.False(renderer.OverlayVisible);
        Assert.Equal("draft", submitted?.Text);
    }

    [Fact]
    public async Task TryClearComposer_ClosesStatsPageAndKeepsDraft()
    {
        var renderer = new SessionRenderer();
        renderer.SeedComposer("draft");
        renderer.ShowStatsPage(new Markup("Stats"));

        Assert.True(renderer.TryClearComposer());
        Assert.False(renderer.OverlayVisible);

        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Equal("draft", submitted?.Text);
    }

    [Fact]
    public async Task DispatchBurstAsync_SideQuestionIgnoresComposerUntilClosed()
    {
        var renderer = new SessionRenderer();
        renderer.SeedComposer("draft");
        renderer.ShowSideQuestion(new SideQuestionSnapshot(
            true,
            [],
            true,
            "why",
            string.Empty,
            null,
            false));
        Assert.True(renderer.SideQuestionOpen);

        var quit = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('q', ConsoleKey.Q, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var typed = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('h', ConsoleKey.H, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var dismissed = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(quit);
        Assert.Null(typed);
        Assert.Null(dismissed);
        Assert.False(renderer.SideQuestionOpen);
        Assert.Equal("draft", submitted?.Text);
    }

    [Fact]
    public async Task DispatchBurstAsync_XClearsSideQuestionWithoutSubmitting()
    {
        var renderer = new SessionRenderer();
        var cleared = false;
        renderer.OnSideCleared = () => cleared = true;
        renderer.ShowSideQuestion(new SideQuestionSnapshot(
            true,
            [new SideExchange("why", "Because.")],
            false,
            string.Empty,
            string.Empty,
            null,
            false));

        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(submitted);
        Assert.True(cleared);
        Assert.False(renderer.SideQuestionOpen);
    }

    [Fact]
    public async Task DispatchBurstAsync_CtrlCClosesSideQuestionWithoutSubmitting()
    {
        var renderer = new SessionRenderer();
        var cancelled = false;
        renderer.OnSideCancelled = () => cancelled = true;
        renderer.SeedComposer("draft");
        renderer.ShowSideQuestion(new SideQuestionSnapshot(
            true,
            [],
            true,
            "why",
            string.Empty,
            null,
            true));

        var submitted = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\u0003', ConsoleKey.C, false, false, true)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        Assert.Null(submitted);
        Assert.True(cancelled);
        Assert.False(renderer.SideQuestionOpen);
        var draft = await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);
        Assert.Equal("draft", draft?.Text);

        renderer.ShowSideQuestion(new SideQuestionSnapshot(
            false,
            [],
            false,
            "why",
            string.Empty,
            "Side question cancelled.",
            false));
        Assert.False(renderer.SideQuestionOpen);
    }

    [Fact]
    public void PauseComposer_RestoresAnOpenSideQuestion()
    {
        var renderer = new SessionRenderer();
        renderer.ShowSideQuestion(SampleSide());

        renderer.PauseComposer();
        Assert.False(renderer.SideQuestionOpen);

        renderer.ResumeComposer();
        Assert.True(renderer.SideQuestionOpen);
    }

    [Fact]
    public async Task PauseComposer_LeavesADismissedSideQuestionClosed()
    {
        var renderer = new SessionRenderer();
        renderer.ShowSideQuestion(SampleSide());
        await renderer.DispatchBurstAsync(
            [new ConsoleKeyInfo('\u001b', ConsoleKey.Escape, false, false, false)],
            static _ => false,
            CancellationToken.None,
            checkSize: false);

        renderer.PauseComposer();
        renderer.ResumeComposer();

        Assert.False(renderer.SideQuestionOpen);
    }

    [Fact]
    public void PauseComposer_ShowsASideQuestionThatArrivesWhilePaused()
    {
        var renderer = new SessionRenderer();
        renderer.PauseComposer();
        renderer.ShowSideQuestion(SampleSide());
        Assert.False(renderer.SideQuestionOpen);

        renderer.ResumeComposer();

        Assert.True(renderer.SideQuestionOpen);
    }

    [Fact]
    public void PauseComposer_IgnoresASideUpdateThatDoesNotAnnounce()
    {
        var renderer = new SessionRenderer();
        renderer.PauseComposer();
        renderer.ShowSideQuestion(new SideQuestionSnapshot(
            false,
            [new SideExchange("why", "Because.")],
            false,
            string.Empty,
            string.Empty,
            null,
            false));

        renderer.ResumeComposer();

        Assert.False(renderer.SideQuestionOpen);
    }

    [Fact]
    public void PauseComposer_DoesNotReopenAfterTheSideQuestionIsCleared()
    {
        var renderer = new SessionRenderer();
        renderer.ShowSideQuestion(SampleSide());
        renderer.PauseComposer();
        renderer.ShowSideQuestion(SideQuestionSnapshot.Empty);

        renderer.ResumeComposer();

        Assert.False(renderer.SideQuestionOpen);
    }

    [Fact]
    public void WindowLines_ScrollsATallQuestionAndStopsAtTheEnds()
    {
        var lines = new PaintLine[5];
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = PaintLine.Colored("white", i.ToString());
        }

        var scroll = 0;
        var window = SessionRenderer.WindowLines(lines, 2, ref scroll);
        Assert.Equal(["0", "1"], window.Select(static line => line.Plain).ToArray());

        Assert.True(SessionRenderer.MoveOverlayScroll(scroll, lines.Length - 2, towardTop: -1, out scroll));
        window = SessionRenderer.WindowLines(lines, 2, ref scroll);
        Assert.Equal(["1", "2"], window.Select(static line => line.Plain).ToArray());

        Assert.False(SessionRenderer.MoveOverlayScroll(0, hidden: 0, towardTop: -1, out scroll));
        Assert.Equal(0, scroll);
        Assert.False(SessionRenderer.MoveOverlayScroll(3, hidden: 3, towardTop: -1, out var stuck));
        Assert.Equal(3, stuck);
    }

    [Fact]
    public void Reveal_FollowsTheChoiceAndKeepsAVisibleRow()
    {
        var lines = new[]
        {
            new PaintLine("header", "header"),
            new PaintLine("[lightsteelblue]>[/]", ">"),
            new PaintLine("[bold lightsteelblue]|[/]", "|")
        };

        Assert.Equal(1, SessionRenderer.FindFollowRow(lines[..2]));
        Assert.Equal(2, SessionRenderer.FindFollowRow(lines));
        Assert.Equal(4, SessionRenderer.Reveal(scroll: 0, rows: 3, anchor: 6, lineCount: 10));
        Assert.Equal(2, SessionRenderer.Reveal(scroll: 2, rows: 3, anchor: 3, lineCount: 10));
        Assert.Equal(1, SessionRenderer.Reveal(scroll: 4, rows: 3, anchor: 1, lineCount: 10));
    }

    [Fact]
    public void WindowCardLines_PinsTheFrameAndScrollsTheInterior()
    {
        var lines = new PaintLine[8];
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = PaintLine.Colored("white", i.ToString());
        }

        var scroll = 0;
        var window = SessionRenderer.WindowCardLines(lines, 4, ref scroll);
        Assert.Equal(["0", "1", "2", "7"], window.Select(static line => line.Plain).ToArray());

        Assert.True(SessionRenderer.MoveOverlayScroll(scroll, lines.Length - 4, towardTop: -1, out scroll));
        window = SessionRenderer.WindowCardLines(lines, 4, ref scroll);
        Assert.Equal(["0", "2", "3", "7"], window.Select(static line => line.Plain).ToArray());

        scroll = int.MaxValue;
        window = SessionRenderer.WindowCardLines(lines, 4, ref scroll);
        Assert.Equal(4, scroll);
        Assert.Equal(["0", "5", "6", "7"], window.Select(static line => line.Plain).ToArray());
    }

    [Fact]
    public void WindowCardLines_ReturnsACardThatFitsUnchanged()
    {
        var lines = new[]
        {
            PaintLine.Colored("white", "top"),
            PaintLine.Colored("white", "body")
        };
        var scroll = 3;

        var window = SessionRenderer.WindowCardLines(lines, 6, ref scroll);

        Assert.Same(lines, window);
        Assert.Equal(0, scroll);
    }

    [Fact]
    public void WindowCardLines_KeepsSideQuestionBordersWhileScrolled()
    {
        const int width = 80;
        var answer = string.Join(
            '\n',
            Enumerable.Range(0, 24).Select(static i => "answer line " + i));
        var snapshot = new SideQuestionSnapshot(
            true,
            [new SideExchange("why", answer)],
            false,
            string.Empty,
            string.Empty,
            null,
            false);

        var lines = WidgetPaint.Lines(SideQuestionWidget.Create(snapshot, 0), width);
        Assert.True(lines.Count > 12);

        var scroll = int.MaxValue;
        var window = SessionRenderer.WindowCardLines(lines, 12, ref scroll);

        Assert.Equal(12, window.Count);
        Assert.Contains("Side question", window[0].Plain, StringComparison.Ordinal);
        Assert.Contains('╭', window[0].Plain);
        Assert.Contains('╯', window[^1].Plain);
        Assert.Equal(lines[^1].Plain, window[^1].Plain);
        Assert.All(window, line => Assert.True(TextWidth.Measure(line.Plain) <= width));
    }

    [Fact]
    public void FrameRows_KeepsThePinnedSideQuestionFrameInsideTheOverlaySlot()
    {
        const int width = 80;
        var answer = string.Join(
            '\n',
            Enumerable.Range(0, 24).Select(static i => "answer line " + i));
        var snapshot = new SideQuestionSnapshot(
            true,
            [new SideExchange("why", answer)],
            false,
            string.Empty,
            string.Empty,
            null,
            false);
        var lines = WidgetPaint.Lines(SideQuestionWidget.Create(snapshot, 0), width);

        var scroll = int.MaxValue;
        var window = SessionRenderer.WindowCardLines(lines, 12, ref scroll);
        var regions = ShellLayout.Measure(
            width,
            height: 24,
            composerWanted: 1,
            overlayWanted: window.Count,
            queueWanted: 0,
            progressWanted: 1,
            todoWanted: 0);

        var frame = FrameRows.Assemble(
            regions,
            transcript: [],
            overlay: window,
            status: PaintLine.Blank,
            queue: [],
            composer: new ComposerView([PaintLine.Blank], 0, 0));

        Assert.Equal(12, regions.OverlayRows);
        Assert.Equal(window[0].Plain, frame[regions.OverlayTop].Plain);
        Assert.Equal(window[^1].Plain, frame[regions.OverlayTop + regions.OverlayRows - 1].Plain);
        Assert.Contains("Side question", frame[regions.OverlayTop].Plain, StringComparison.Ordinal);
        Assert.Contains('╭', frame[regions.OverlayTop].Plain);
        Assert.Contains('╯', frame[regions.OverlayTop + regions.OverlayRows - 1].Plain);
    }

    [Fact]
    public void RevealCard_FollowsInsideThePinnedFrame()
    {
        // Rows 0 and 19 are the frame, so the interior holds rows 1..18 inside
        // a 6-row window (4 visible interior rows).
        Assert.Equal(14, SessionRenderer.RevealCard(scroll: 0, rows: 6, anchor: 18, lineCount: 20));
        Assert.Equal(0, SessionRenderer.RevealCard(scroll: 5, rows: 6, anchor: 1, lineCount: 20));
        Assert.Equal(1, SessionRenderer.RevealCard(scroll: 0, rows: 6, anchor: 5, lineCount: 20));
    }

    private static SideQuestionSnapshot SampleSide() =>
        new(
            true,
            [new SideExchange("why", "Because.")],
            false,
            string.Empty,
            string.Empty,
            null,
            false);
}
