using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Plugins.Clients;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

/// <summary>
/// Runs a real session with no terminal. A second front end can drive the
/// engine only if everything it needs arrives as events.
/// </summary>
public sealed class CodingSessionHeadlessTests
{
    [Theory]
    [InlineData("default", 3)]
    [InlineData("classic", 3)]
    [InlineData("heuristic", 2)]
    [InlineData("provider", 5)]
    public async Task StreamProgress_UsesSelectedEstimator(string type, int expected)
    {
        var selection = type == "provider" ? new EstimatorSelection(type) : new EstimatorSelection("builtin", type);
        var client = new ScriptedStreamingClient(TextRound("abcdefghij"));
        using var session = new HeadlessSession(client, settings: HeadlessSession.ScriptedSettings()
            .WithTokenEstimator(selection).WithEstimatedTokens(true));
        await session.Session.StartAsync(CancellationToken.None);
        await session.RunTurnAsync("first");

        var delta = Assert.Single(session.Observer.Events.OfType<StreamReceived>(),
            item => item.StreamEvent is ChatTextDelta);
        Assert.Equal(expected, delta.EstimatedTokens);
    }

    [Fact]
    public async Task EstimatorList_ShowsActiveResolvedAndNextLaunchInDocument()
    {
        using var session = new HeadlessSession(new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings().WithTokenEstimator(new("auto")));
        await session.Session.StartAsync(CancellationToken.None);
        await session.Session.SubmitAsync("/estimator adaptive", CancellationToken.None);
        await session.Session.SubmitAsync("/estimator list", CancellationToken.None);
        var document = session.Observer.Events.OfType<DocumentWritten>().Last().Document;
        Assert.Equal("Token estimators", document.Title);
        Assert.Contains("Next launch", document.ToText());
        Assert.Contains("Resolved", document.ToText());
        Assert.Contains("plugin scripted custom", document.ToText());
    }

    [Fact]
    public async Task EstimatorChrome_DistinguishesFallbackFromSavedSelection()
    {
        using var session = new HeadlessSession(new ScriptedStreamingClient(), settings: HeadlessSession.ScriptedSettings()
            .WithTokenEstimator(new("plugin", "unavailable", "missing")));
        await session.Session.StartAsync(CancellationToken.None);

        var initial = Assert.Single(session.Observer.Events.OfType<SessionStarted>()).Chrome;
        Assert.Equal("classic", initial.TokenEstimator);
        Assert.True(initial.TokenEstimatorFallback);
        Assert.Equal("plugin missing unavailable", initial.TokenEstimatorFallbackFrom);
        Assert.Null(initial.TokenEstimatorNextLaunch);

        await session.Session.SubmitAsync("/estimator adaptive", CancellationToken.None);
        var changed = session.Observer.Events.OfType<ChromeChanged>().Last().Chrome;
        Assert.Equal(initial.TokenEstimator, changed.TokenEstimator);
        Assert.Equal(initial.TokenEstimatorFallbackFrom, changed.TokenEstimatorFallbackFrom);
        Assert.Equal("adaptive", changed.TokenEstimatorNextLaunch);
    }

    [Fact]
    public async Task Estimator_SelectionOnlyAffectsNextLaunch()
    {
        var text = new string('字', 100);
        var client = new ScriptedStreamingClient(TextRound(text, new TokenUsage(50, 60)));
        using var session = new HeadlessSession(client);
        await session.Session.StartAsync(CancellationToken.None);
        await session.Session.SubmitAsync("/estimator adaptive", CancellationToken.None);
        var selected = session.Observer.Events.OfType<ChromeChanged>().Last().Chrome;
        Assert.Equal("adaptive", selected.TokenEstimatorNextLaunch);
        Assert.Null(selected.TokenEstimatorFallbackFrom);
        await session.RunTurnAsync("first");
        Assert.False(Directory.Exists(Path.Combine(session.Home.Root, "estimators")));
        Assert.Contains("adaptive", File.ReadAllText(session.Home.ConfigPath));
        await session.Session.SubmitAsync("/estimator classic", CancellationToken.None);
        Assert.Null(session.Observer.Events.OfType<ChromeChanged>().Last().Chrome.TokenEstimatorNextLaunch);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("provider")]
    [InlineData("plugin")]
    public async Task Estimator_ContributedLearnerUsesHostStorage(string type)
    {
        var client = new ScriptedStreamingClient(TextRound("sample", new TokenUsage(10, 7)));
        var choice = type == "plugin"
            ? new EstimatorSelection(type, "custom", "scripted")
            : new EstimatorSelection(type);
        using var session = new HeadlessSession(client,
            settings: HeadlessSession.ScriptedSettings().WithTokenEstimator(choice));
        await session.Session.StartAsync(CancellationToken.None);
        await session.RunTurnAsync("first");
        var file = Assert.Single(Directory.GetFiles(Path.Combine(session.Home.Root, "estimators"), "*.json"));
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("[7]", saved.RootElement.GetProperty("State").GetRawText());
    }

    [Fact]
    public async Task Estimator_AdaptivePersistsOnlyNumbers()
    {
        var text = new string('字', 100);
        var client = new ScriptedStreamingClient(TextRound(text, new TokenUsage(50, 60)));
        using var session = new HeadlessSession(client,
            settings: HeadlessSession.ScriptedSettings().WithTokenEstimator(new("builtin", "adaptive")));
        await session.Session.StartAsync(CancellationToken.None);
        await session.RunTurnAsync("first");
        var file = Assert.Single(Directory.GetFiles(Path.Combine(session.Home.Root, "estimators"), "*.json"));
        using var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        Assert.Contains(saved.RootElement.GetProperty("State").EnumerateArray(), value => value.GetDouble() > 0);
        var stats = session.Session.GetEstimatorStatistics();
        Assert.Equal(1, stats.AcceptedSamples);
        Assert.Equal(2d / 3, stats.MeanAbsolutePercentageError!.Value, 6);
        Assert.Equal(0, session.Session.ResetEstimatorStatistics().AcceptedSamples);
        using var cleared = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        Assert.Empty(cleared.RootElement.GetProperty("State").EnumerateArray());
    }

    [Fact]
    public async Task RunTurn_ReusesSystemPromptUntilModeChanges()
    {
        var client = new ScriptedStreamingClient(TextRound("first"), TextRound("second"), TextRound("third"));
        using var session = new HeadlessSession(
            client,
            prepare: (home, _) =>
            {
                var prompts = Path.Combine(home.Root, "prompts");
                Directory.CreateDirectory(prompts);
                File.WriteAllText(Path.Combine(prompts, "work.md"), "Git={{is_git_repo}} At={{datetime}}");
                File.WriteAllText(Path.Combine(prompts, "plan.md"), "Plan Git={{is_git_repo}} At={{datetime}}");
            });

        await session.Session.StartAsync(CancellationToken.None);
        await session.RunTurnAsync("first");
        var firstSystem = Assert.IsType<ChatMessage>(client.LastRequest!.Items[0]);
        Assert.StartsWith("Git=no At=", firstSystem.Text, StringComparison.Ordinal);

        Directory.CreateDirectory(Path.Combine(session.WorkspacePath, ".git"));
        await session.RunTurnAsync("second");
        var secondSystem = Assert.IsType<ChatMessage>(client.LastRequest!.Items[0]);
        Assert.Equal(firstSystem.Text, secondSystem.Text);

        Assert.True(session.Session.TrySetMode("plan", out _));
        await session.RunTurnAsync("third");
        var thirdSystem = Assert.IsType<ChatMessage>(client.LastRequest!.Items[0]);
        Assert.StartsWith("Plan Git=yes At=", thirdSystem.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/quick")]
    [InlineData("/quick list")]
    [InlineData("/shortcuts")]
    public async Task QuickCommand_ListsMissingDirectoryAsDocument(string command)
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync(command, CancellationToken.None);
        var text = Assert.Single(headless.Observer.Events.OfType<DocumentWritten>()).Document.ToText();
        Assert.Contains(headless.Home.ShortcutsDirectory, text, StringComparison.Ordinal);
        Assert.Contains("No quick prompts found.", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(headless.Home.ShortcutsDirectory));
        Assert.Empty(headless.Observer.Events.OfType<UserMessageSent>());
    }

    [Theory]
    [InlineData("/quick send", "Usage:")]
    [InlineData("/quick list extra", "Usage:")]
    [InlineData("/quick fill review", "Usage:")]
    [InlineData("/quick send missing", "was not found")]
    [InlineData("/shortcuts send invalid", "Prompt is empty")]
    public async Task QuickCommand_ReportsInvalidInput(string command, string error)
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        Directory.CreateDirectory(headless.Home.ShortcutsDirectory);
        await File.WriteAllTextAsync(Path.Combine(headless.Home.ShortcutsDirectory, "invalid.md"), "");
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync(command, CancellationToken.None);
        Assert.Contains(error, Assert.Single(headless.Observer.Events.OfType<ErrorWritten>()).Text, StringComparison.Ordinal);
        Assert.Null(headless.Session.TurnTask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuickCommand_BusyQueuesExactBodyThroughBothInputPaths(bool pump)
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        Directory.CreateDirectory(headless.Home.ShortcutsDirectory);
        const string body = "  Review this\r\nwith care\n";
        await File.WriteAllTextAsync(Path.Combine(headless.Home.ShortcutsDirectory, "review my diff.md"), body);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        if (pump)
        {
            await headless.Session.EnqueueAsync("/shortcuts send review my diff", CancellationToken.None);
        }
        else
        {
            await headless.Session.SubmitAsync("/quick send review my diff", CancellationToken.None);
        }

        Assert.Equal(body, Assert.Single(headless.Observer.Events.OfType<QueueChanged>().Last().Items));
        Assert.False(headless.Session.TurnTask!.IsCompleted);
        Assert.Empty(headless.Observer.Events.OfType<ErrorWritten>());
        headless.Session.TryInterrupt();
        await headless.Session.FinishTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task QuickPrompt_PreservesActualBodyInSessionAndHistory()
    {
        var client = new ScriptedStreamingClient(TextRound("done"));
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        const string body = "  审查代码\n第二行\n";
        Directory.CreateDirectory(headless.Home.ShortcutsDirectory);
        await File.WriteAllTextAsync(Path.Combine(headless.Home.ShortcutsDirectory, "review diff.md"), body);
        await headless.Session.SubmitAsync("/quick send review diff", CancellationToken.None);
        await headless.Session.TurnTask!;
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
        Assert.Equal(body, Assert.Single(headless.Observer.Events.OfType<UserMessageSent>()).Text);
        var history = new CrystalCode.Engine.Home.PromptHistoryStore(headless.Home, headless.WorkspacePath);
        Assert.Contains(body, await history.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task QuickPrompt_BusyQueuesWithoutInterruptingAndRejectsCommands()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        await headless.Session.SubmitQuickPromptAsync("follow up", false, CancellationToken.None);
        Assert.False(headless.Session.TurnTask!.IsCompleted);
        Assert.Equal("follow up", Assert.Single(headless.Observer.Events.OfType<QueueChanged>().Last().Items));
        await Assert.ThrowsAsync<ArgumentException>(() => headless.Session.SubmitQuickPromptAsync(
            "\n /clear", false, CancellationToken.None));
        headless.Session.TryInterrupt();
        await headless.Session.FinishTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Turn_PublishesOrderedEventsAndFinishesCompleted()
    {
        var client = new ScriptedStreamingClient(
            TextRound("Hello there.", new TokenUsage(10, 5)));
        using var headless = new HeadlessSession(client);

        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("hi");

        var events = headless.Observer.Events;
        var started = IndexOf<SessionStarted>(events);
        var sent = IndexOf<UserMessageSent>(events);
        var begun = IndexOf<TurnStarted>(events);
        var streamed = IndexOf<StreamReceived>(events);
        var finished = IndexOf<TurnFinished>(events);
        Assert.True(started < sent);
        Assert.True(sent < begun);
        Assert.True(begun < streamed);
        Assert.True(streamed < finished);

        Assert.Equal("hi", ((UserMessageSent)events[sent]).Text);
        var text = string.Concat(
            events.OfType<StreamReceived>()
                .Select(static received => received.StreamEvent)
                .OfType<ChatTextDelta>()
                .Select(static delta => delta.Text));
        Assert.Equal("Hello there.", text);

        var result = ((TurnFinished)events[finished]).Result;
        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(1, result.ModelCallCount);
        Assert.False(headless.Session.TurnActive);
    }

    [Fact]
    public async Task Turn_RunsWorkspaceToolWithoutAskingForApproval()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "read", """{"path":"notes.txt"}"""),
            TextRound("It says alpha."));
        using var headless = new HeadlessSession(client);
        await File.WriteAllTextAsync(
            Path.Combine(headless.WorkspacePath, "notes.txt"),
            "alpha");

        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("read the notes");

        var events = headless.Observer.Events;
        var issued = events.OfType<ToolCallsIssued>().Single();
        Assert.Equal("read", Assert.Single(issued.Calls).Name);
        var received = events.OfType<ToolResultsReceived>().Single();
        Assert.Contains("alpha", Assert.Single(received.Results).Text, StringComparison.Ordinal);
        Assert.True(IndexOf<ToolCallsIssued>(events) < IndexOf<ToolResultsReceived>(events));

        var result = events.OfType<TurnFinished>().Single().Result;
        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, result.ModelCallCount);
        Assert.Equal(1, result.ToolCallCount);
        Assert.Equal(0, headless.Approvals.Count);
    }

    [Fact]
    public async Task Turn_AnUnknownToolFailsAloneAndTheValidCallsStillRun()
    {
        var client = new ScriptedStreamingClient(
            [
                JsonChatToolCallDelta(0, 0, "c1", "read", """{"path":"notes.txt"}"""),
                JsonChatToolCallDelta(0, 1, "c2", "find_placeholder", ""),
                JsonChatToolCallDelta(0, 2, "c3", "list", ""),
                new ChatCandidateCompleted(0, FinishReason.ToolCalls)
            ],
            TextRound("Done."));
        using var headless = new HeadlessSession(client);
        await File.WriteAllTextAsync(Path.Combine(headless.WorkspacePath, "notes.txt"), "alpha");

        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("look around");

        var events = headless.Observer.Events;
        var results = events.OfType<ToolResultsReceived>().Single().Results;
        Assert.Equal(["c1", "c2", "c3"], results.Select(result => result.CallId));
        Assert.Contains("alpha", results[0].Text, StringComparison.Ordinal);
        Assert.Equal(ToolResultStatus.Failure, results[1].Status);
        Assert.StartsWith("Tool 'find_placeholder' is not available.", results[1].Text, StringComparison.Ordinal);
        var metrics = events.OfType<ChromeChanged>().Last().Chrome.Metrics;
        Assert.Equal(2, metrics.Succeeded);
        Assert.Equal(1, metrics.Failed);
        Assert.Equal(0, metrics.Rejected);
        Assert.Equal(metrics, headless.ReadSaved().Metrics);
        Assert.Equal(ToolResultStatus.Success, results[2].Status);
        Assert.Empty(events.OfType<ErrorWritten>());
        var finished = events.OfType<TurnFinished>().Single().Result;
        Assert.Equal(TurnStopReason.Completed, finished.StopReason);
        Assert.Equal(2, finished.ModelCallCount);
    }

    [Fact]
    public async Task Turn_DeniedToolIsSeparateFromExecutionFailuresAndSurvivesResume()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("denied", "read", """{"path":"../outside.txt"}"""),
            TextRound("Stopped."));
        using var original = new HeadlessSession(client);
        await original.Session.StartAsync(CancellationToken.None);
        await original.RunTurnAsync("read outside");
        var saved = original.ReadSaved();
        Assert.Equal(1, saved.Metrics?.Rejected);
        Assert.Equal(0, saved.Metrics?.Failed);
        Assert.NotNull(saved.Metrics?.FirstTokenTicks);
        Assert.True(saved.Metrics?.RequestTicks >= saved.Metrics?.FirstTokenTicks);
        using var resumed = new HeadlessSession(new ScriptedStreamingClient(), saved);
        await resumed.Session.StartAsync(CancellationToken.None);
        Assert.Equal(saved.Metrics, Assert.Single(resumed.Observer.Events.OfType<SessionStarted>()).Chrome.Metrics);
        await resumed.Session.SubmitAsync("/clear", CancellationToken.None);
        Assert.Equal(0, resumed.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Metrics.Rejected);
    }

    [Fact]
    public async Task Turn_ANoParameterCallIsRecordedWithAnEmptyObject()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "list", ""),
            TextRound("Done."));
        using var headless = new HeadlessSession(client);

        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("list files");

        var issued = headless.Observer.Events.OfType<ToolCallsIssued>().Single();
        Assert.Equal("{}", Assert.Single(issued.Calls).Arguments);
        var replayed = client.LastRequest!.Items.OfType<ToolCall>().Single();
        Assert.Equal("{}", replayed.Arguments);
    }

    [Fact]
    public async Task ToolsBuiltinDisable_PersistsAndRemovesToolFromTheLiveCatalog()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/tools builtin plan disable read", CancellationToken.None);
        await headless.Session.SubmitAsync("/tools", CancellationToken.None);

        var listed = headless.Observer.Events.OfType<ToolsListed>().Last();
        Assert.DoesNotContain(listed.Report.Plan, tool => tool.Name == ReadTool.ToolName);
        Assert.Contains(listed.Report.Work, tool => tool.Name == ReadTool.ToolName);
        Assert.Contains(
            "disabledBuiltInTools",
            File.ReadAllText(headless.Home.ConfigPath),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2L, null, 2L)]
    [InlineData(null, 4L, 4L)]
    public async Task SecondTurn_ReportsCumulativeUsageOnTopOfTheFirst(long? first, long? second, long expected)
    {
        var client = new ScriptedStreamingClient(
            TextRound("one", new TokenUsage(10, 5, first)),
            TextRound("two", new TokenUsage(40, 8, second)));
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("first");
        headless.Observer.Clear();

        await headless.RunTurnAsync("second");

        var events = headless.Observer.Events;
        var interim = events.OfType<UsageChanged>().Where(static usage => usage.Interim).ToArray();
        Assert.NotEmpty(interim);
        var cumulative = new TokenUsage(50, 13, expected);
        Assert.All(interim, usage => Assert.Equal(cumulative, usage.CumulativeUsage));

        // Context moves only when the response finishes, so a mid-stream
        // update still shows the previous response's figure.
        Assert.All(interim.SkipLast(1), usage => Assert.Equal(10, usage.Usage?.InputTokenCount));
        Assert.Equal(40, interim[^1].Usage?.InputTokenCount);

        var finished = events.OfType<TurnFinished>().Single();
        Assert.Equal(40, finished.Usage?.InputTokenCount);
        Assert.Equal(second, finished.Usage?.ReasoningTokenCount);
        Assert.Equal(cumulative, finished.CumulativeUsage);
        Assert.Equal(expected, headless.ReadSaved().CumulativeUsage!.ReasoningTokenCount);
        Assert.Equal(200_000, finished.ContextWindow);
    }

    [Fact]
    public async Task TryInterrupt_StopsARunningTurnAsInterrupted()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);

        var quit = await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(quit);
        Assert.True(headless.Session.TurnActive);
        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);

        var finished = headless.Observer.Events.OfType<TurnFinished>().Single();
        Assert.Equal(TurnStopReason.Interrupted, finished.Result.StopReason);
        Assert.False(headless.Session.TurnActive);
        Assert.False(headless.Session.TryInterrupt());
    }

    [Fact]
    public async Task Submit_WorkspaceChangeWhileWorkingStaysPut()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        var root = new Workspace(headless.WorkspacePath).Root;

        var quit = await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var cd = await headless.Session.SubmitAsync("/cd " + root, CancellationToken.None);
        var space = await headless.Session.SubmitAsync("/space", CancellationToken.None);
        var shown = await headless.Session.SubmitAsync("/cd", CancellationToken.None);

        Assert.False(quit);
        Assert.False(cd);
        Assert.False(space);
        Assert.False(shown);
        Assert.True(headless.Session.TurnActive);
        Assert.Equal(
            2,
            headless.Observer.Events.OfType<ErrorWritten>().Count(
                error => error.Text == "Finish the current turn before changing workspace."));
        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text == root);
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text.StartsWith("Workspace  ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(headless.SpaceDirectory));

        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Submit_EmptyWhileWorkingLeavesTheTurnRunning()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);

        var quit = await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var empty = await headless.Session.SubmitAsync(string.Empty, CancellationToken.None);
        var blank = await headless.Session.SubmitAsync("   ", CancellationToken.None);

        Assert.False(quit);
        Assert.False(empty);
        Assert.False(blank);
        Assert.True(headless.Session.TurnActive);
        Assert.DoesNotContain(headless.Observer.Events, static item => item is TurnFinished);

        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Submit_EmptyWhileQueuedInterruptsTheTurn()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);

        var quit = await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var queued = await headless.Session.SubmitAsync("follow up", CancellationToken.None);
        var empty = await headless.Session.SubmitAsync(string.Empty, CancellationToken.None);
        await headless.Session.CompleteTurnAsync(CancellationToken.None);

        Assert.False(quit);
        Assert.False(queued);
        Assert.False(empty);
        var finished = headless.Observer.Events.OfType<TurnFinished>().Single();
        Assert.Equal(TurnStopReason.Interrupted, finished.Result.StopReason);
        Assert.Contains(
            headless.Observer.Events.OfType<UserMessageSent>(),
            static user => user.Text == "follow up");
        Assert.True(headless.Session.TurnActive);

        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Enqueue_BlankWhileQueuedInterruptsTheTurn()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);

        var quit = await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        headless.Session.Enqueue(string.Empty);
        Assert.True(headless.Session.TurnActive);
        Assert.DoesNotContain(headless.Observer.Events, static item => item is TurnFinished);

        headless.Session.Enqueue("follow up");
        headless.Session.Enqueue("   ");
        await headless.Session.CompleteTurnAsync(CancellationToken.None);

        Assert.False(quit);
        var finished = headless.Observer.Events.OfType<TurnFinished>().Single();
        Assert.Equal(TurnStopReason.Interrupted, finished.Result.StopReason);
        Assert.Contains(
            headless.Observer.Events.OfType<UserMessageSent>(),
            static user => user.Text == "follow up");

        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Enqueue_ClearDuringTurnStopsAndStartsANewSession()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var sessionId = headless.Session.SessionId;

        headless.Session.Enqueue("/clear");
        headless.Session.Enqueue("/clear");
        Assert.Contains(
            headless.Observer.Events.OfType<QueueChanged>(),
            queue => queue.Items.Count == 2
                && queue.Items[0] == "/clear"
                && queue.Items[1] == "/clear");
        await headless.Session.CompleteTurnAsync(CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(
            2,
            headless.Observer.Events.OfType<NoteWritten>().Count(
                note => note.Text == "New conversation"));

        Assert.NotEqual(sessionId, headless.Session.SessionId);
        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text == "New conversation");
        Assert.False(headless.Session.TurnActive);
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text.Contains("/clear", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enqueue_ModelDuringTurnRunsWithoutStopping()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("long task", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        headless.Session.Enqueue("/model");

        Assert.True(headless.Session.TurnActive);
        Assert.False(headless.Session.TurnTask!.IsCompleted);
        Assert.DoesNotContain(headless.Observer.Events.OfType<ErrorWritten>(), _ => true);
        Assert.True(headless.Session.TryInterrupt());
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    [Fact]
    public void RunsWhileBusy_IsTheReportingAllowList()
    {
        SessionVerb[] allowed =
        [
            SessionVerb.Help,
            SessionVerb.Status,
            SessionVerb.Stats,
            SessionVerb.Todos,
            SessionVerb.Sessions,
            SessionVerb.Child,
            SessionVerb.Retry,
            SessionVerb.Agents,
            SessionVerb.Tokens,
            SessionVerb.Verbose,
            SessionVerb.StatusLine,
            SessionVerb.Btw,
            SessionVerb.Attach,
            SessionVerb.Theme
        ];

        foreach (SessionVerb verb in Enum.GetValues<SessionVerb>())
        {
            Assert.Equal(allowed.Contains(verb), CodingSession.RunsWhileBusy(verb));
        }
    }

    [Fact]
    public async Task Turn_ProviderFailurePublishesTheErrorAndFinishes()
    {
        using var headless = new HeadlessSession(new ThrowingStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("hello");

        var error = headless.Observer.Events.OfType<ErrorWritten>().Single();
        Assert.Equal("The model provider denied access. Check the configured credentials and model access.", error.Text);
        Assert.Equal(error.Text, error.Failure?.Summary);
        Assert.Equal(401, error.Failure?.HttpStatusCode);
        Assert.Equal("invalid_api_key", error.Failure?.ErrorCode);
        Assert.Contains("Invalid API key", error.Failure?.Message, StringComparison.Ordinal);
        Assert.Contains("Invalid API key", error.Failure?.ProviderMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-test-secret", error.Failure?.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-json-secret", error.Failure?.ProviderMessage, StringComparison.Ordinal);
        Assert.Contains("HTTP status: 401", error.Failure?.ToDisplayText(), StringComparison.Ordinal);
        var archivedFailure = ErrorWritten.ArchivedTurnFailure(error.ToArchiveMessage());
        Assert.Equal(error.Failure, archivedFailure);
        var finished = headless.Observer.Events.OfType<TurnFinished>().Single();
        Assert.Equal(TurnStopReason.Failed, finished.Result.StopReason);
        Assert.Contains(
            finished.Result.Transcript,
            static item => item is ChatMessage message
                && message.Role == ChatRole.User
                && message.Text == "hello");
        Assert.False(headless.Session.TurnActive);
    }

    [Fact]
    public async Task Retry_ReplaysTheFailedModelRequestOnlyWhenTheLastTurnFailed()
    {
        var client = new FailOnceStreamingClient();
        using var headless = new HeadlessSession(client);
        await File.WriteAllTextAsync(Path.Combine(headless.WorkspacePath, "notes.txt"), "alpha");
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("read the notes");
        Assert.Single(headless.Observer.Events.OfType<ToolCallsIssued>());
        headless.Observer.Clear();
        await headless.Session.SubmitAsync("/retry", CancellationToken.None);
        await headless.Session.TurnTask!;
        await headless.Session.CompleteTurnAsync(CancellationToken.None);

        Assert.Equal(3, client.Requests.Count);
        Assert.Same(client.Requests[1], client.Requests[2]);
        Assert.Contains(client.Requests[1].Items, static item => item is ToolResult);
        Assert.Empty(headless.Observer.Events.OfType<UserMessageSent>());
        Assert.Empty(headless.Observer.Events.OfType<ToolCallsIssued>());
        Assert.Equal(TurnStopReason.Completed, Assert.Single(headless.Observer.Events.OfType<TurnFinished>()).Result.StopReason);
        Assert.DoesNotContain(headless.Observer.Events.OfType<ErrorWritten>(), error => error.Text.Contains("no failed", StringComparison.OrdinalIgnoreCase));

        headless.Observer.Clear();
        await headless.Session.SubmitAsync("/retry", CancellationToken.None);
        Assert.Contains(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text == "There is no failed model request to retry.");
        Assert.Equal(3, client.Requests.Count);
    }

    [Fact]
    public async Task Reload_ClearsTheFailedRequestAndExplainsWhyRetryIsUnavailable()
    {
        var client = new FailOnceStreamingClient();
        using var headless = new HeadlessSession(client);
        await File.WriteAllTextAsync(Path.Combine(headless.WorkspacePath, "notes.txt"), "alpha");
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("read the notes");
        headless.Observer.Clear();

        await headless.Session.SubmitAsync("/promptset --reload", CancellationToken.None);
        await headless.Session.SubmitAsync("/retry", CancellationToken.None);

        Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note =>
            note.Text == "The previous failed model request is no longer available through /retry.");
        Assert.Equal("There is no failed model request to retry.", Assert.Single(headless.Observer.Events.OfType<ErrorWritten>()).Text);
        Assert.Equal(2, client.Requests.Count);
    }

    [Theory]
    [InlineData("/quit")]
    [InlineData("/exit")]
    public async Task Submit_QuitCommandAsksTheFrontEndToExit(string input)
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        var quit = await headless.Session.SubmitAsync(input, CancellationToken.None);

        Assert.True(quit);
        Assert.False(headless.Session.TurnActive);
        Assert.DoesNotContain(headless.Observer.Events, static e => e is TurnStarted);
    }

    [Fact]
    public async Task StatsCommand_PublishesTokenAndToolSummaryPage()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "read", """{"path":"notes.txt"}"""),
            TextRound("It says alpha."));
        using var headless = new HeadlessSession(client);
        await File.WriteAllTextAsync(Path.Combine(headless.WorkspacePath, "notes.txt"), "alpha");
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("read notes");
        headless.Observer.Clear();

        var quit = await headless.Session.SubmitAsync("/stats", CancellationToken.None);

        Assert.False(quit);
        var stats = headless.Observer.Events.OfType<StatsReported>().Single();
        Assert.False(stats.AllWorkspaces);
        Assert.True(stats.Report.Sessions >= 1);
        Assert.Contains(stats.Report.TopTools, static tool => tool.Name == "read" && tool.Count >= 1);
    }

    private static int IndexOf<TEvent>(IReadOnlyList<SessionEvent> events)
        where TEvent : SessionEvent
    {
        for (var index = 0; index < events.Count; index++)
        {
            if (events[index] is TEvent)
            {
                return index;
            }
        }

        throw new Xunit.Sdk.XunitException($"No {typeof(TEvent).Name} was published.");
    }

    private static ChatStreamEvent[] TextRound(string text, TokenUsage? usage = null)
    {
        var events = new List<ChatStreamEvent>
        {
            new ChatTextDelta(0, 0, ChatRole.Assistant, text),
            new ChatCandidateCompleted(0, FinishReason.Stop)
        };
        if (usage is not null)
        {
            events.Add(new ChatUsageReceived(usage));
        }

        return [.. events];
    }

    private static ChatStreamEvent[] ToolRound(string callId, string name, string arguments)
    {
        return
        [
            JsonChatToolCallDelta(0, 0, callId, name, arguments),
            new ChatCandidateCompleted(0, FinishReason.ToolCalls)
        ];
    }

    private sealed class ThrowingStreamingClient : IStreamingChatClient
    {
        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new ScriptedProviderException(
                statusCode: 401,
                errorCode: "invalid_api_key",
                message: "OpenAI request failed (HTTP 401, code: invalid_api_key). Invalid API key api_key=sk-test-secret",
                providerMessage: "Invalid API key api_key=sk-test-secret and {\"api_key\":\"sk-json-secret\"}");

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("StreamingTurn uses StreamAsync.");
    }

    private sealed class FailOnceStreamingClient : IStreamingChatClient
    {
        public List<ChatRequest> Requests { get; } = [];

        public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count == 1)
            {
                yield return JsonChatToolCallDelta(0, 0, "c1", "read", """{"path":"notes.txt"}""");
                yield return new ChatCandidateCompleted(0, FinishReason.ToolCalls);
                yield break;
            }

            if (Requests.Count == 2)
            {
                throw new ScriptedProviderException(401, "invalid_api_key", "Access denied.", "Access denied.");
            }

            yield return new ChatTextDelta(0, 0, ChatRole.Assistant, "recovered");
            yield return new ChatCandidateCompleted(0, FinishReason.Stop);
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("StreamingTurn uses StreamAsync.");
    }

    private sealed class ScriptedProviderException(
        int statusCode,
        string errorCode,
        string message,
        string providerMessage) : ChatProviderException(message, statusCode, null, errorCode, null, providerMessage);
}
