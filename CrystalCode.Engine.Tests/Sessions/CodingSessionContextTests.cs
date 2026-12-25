using Crystal;
using Crystal.Chat;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CodingSessionContextTests
{
    // Keep the 24,000-token trigger while leaving room for the summary prompt.
    private const int NarrowContextWindow = 40_000;
    private const double NarrowCompactionThreshold = 0.6;

    [Fact]
    public async Task StatusLineControl_PersistsAndPublishesOnlyKnownOrSavedFields()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient([]),
            settings: Settings().WithStatusLine(new StatusLineSettings(false, ["offline-plugin", "model"])),
            prepare: (home, _) =>
            {
                home.EnsureCreated();
                File.WriteAllText(home.ProvidersPath,
                    System.Text.Json.JsonSerializer.Serialize(SettingsMapper.WriteProviders(Settings().Catalog)));
            });
        await headless.Session.StartAsync(CancellationToken.None);
        var session = headless.Session;
        Assert.Contains("model", session.ListStatusLineFields());
        Assert.DoesNotContain("offline-plugin", session.ListStatusLineFields());
        session.SetStatusLine(new StatusLineSettings(true, ["model", "offline-plugin"], titleCase: false));
        var preferences = headless.Observer.Events.OfType<PreferencesChanged>().Last().Preferences;
        Assert.False(preferences.StatusLineTitleCase);
        Assert.Equal(["model", "offline-plugin"], preferences.StatusLineFields);
        Assert.Throws<ArgumentException>(() => session.SetStatusLine(new StatusLineSettings(true, ["unknown"])));
        Assert.Equal(preferences.StatusLineFields, new DiskSettingsStore(headless.Home).Load().StatusLine.Fields);
    }

    [Fact]
    public async Task Context_CyclesAndSetsBudgetAndRefreshesUsageImmediately()
    {
        var client = new ScriptedStreamingClient([
            new ChatTextDelta(0, 0, ChatRole.Assistant, "Hello"),
            new ChatCandidateCompleted(0, FinishReason.Stop),
            new ChatUsageReceived(new TokenUsage(100, 20))
        ]);
        using var headless = new HeadlessSession(client, settings: Settings(), prepare: (home, _) =>
        {
            home.EnsureCreated();
            File.WriteAllText(home.ProvidersPath,
                System.Text.Json.JsonSerializer.Serialize(SettingsMapper.WriteProviders(Settings().Catalog)));
        });
        await headless.Session.StartAsync(CancellationToken.None);
        Assert.Equal(272000, headless.Observer.Events.OfType<SessionStarted>().Single().Chrome.ContextWindow);
        var menu = headless.Observer.Events.OfType<SlashCommandsChanged>().Last().Commands;
        Assert.Equal(["272k", "1m"], menu.Single(item => item.Name == "context").Arguments!.Select(item => item.Name));

        await headless.Session.SubmitAsync("/context", CancellationToken.None);
        Assert.Equal(1000000, headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.ContextWindow);
        await headless.RunTurnAsync("hi");
        Assert.Equal(1000000, headless.Observer.Events.OfType<TurnFinished>().Single().ContextWindow);

        await headless.Session.SubmitAsync("/context 272k", CancellationToken.None);
        var usage = headless.Observer.Events.OfType<UsageChanged>().Last();
        Assert.Equal(272000, usage.ContextWindow);
        Assert.Equal(100, usage.Usage?.InputTokenCount);
        Assert.Equal(272000, new DiskSettingsStore(headless.Home).Load().ContextWindow);

        await headless.Session.SubmitAsync("/context 128k", CancellationToken.None);
        Assert.Contains(headless.Observer.Events.OfType<ErrorWritten>(), error => error.Text.Contains("not available", StringComparison.Ordinal));
        Assert.Equal(272000, new DiskSettingsStore(headless.Home).Load().ContextWindow);

        await headless.Session.SubmitAsync("/model small", CancellationToken.None);
        Assert.Equal(128000, headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.ContextWindow);
        var smallMenu = headless.Observer.Events.OfType<SlashCommandsChanged>().Last().Commands;
        Assert.Equal("128k", Assert.Single(smallMenu.Single(item => item.Name == "context").ArgumentOptions).Name);
        await headless.Session.SubmitAsync("/model model", CancellationToken.None);
        Assert.Equal(272000, headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.ContextWindow);

        await headless.Session.SubmitAsync("/statusline thinking context-window context-used", CancellationToken.None);
        var preferences = headless.Observer.Events.OfType<PreferencesChanged>().Last().Preferences;
        Assert.Contains("context-window", preferences.StatusLineFields);
    }

    [Fact]
    public async Task Thinking_RestoresTheSavedGearForEachModel()
    {
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>
            {
                ["first"] = new(200_000, thinking: true, thinkingEfforts: ["low", "high"]),
                ["second"] = new(200_000, thinking: true, thinkingEfforts: ["low", "medium", "high"])
            },
            requiresApiKey: false);
        var settings = new HarnessSettings(
                provider.Name,
                "first",
                ApprovalMode.Default,
                0.8,
                HostDefaults.CreateCatalog().Overlay([provider]))
            .WithThinkingEffort(ThinkingSelection.Parse("high"));
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: settings,
            prepare: (home, _) =>
            {
                home.EnsureCreated();
                File.WriteAllText(
                    home.ProvidersPath,
                    System.Text.Json.JsonSerializer.Serialize(SettingsMapper.WriteProviders(settings.Catalog)));
            });
        await headless.Session.StartAsync(CancellationToken.None);

        Assert.Equal("Think High", headless.Observer.Events.OfType<SessionStarted>().Single().Chrome.Thinking);
        await headless.Session.SubmitAsync("/model second", CancellationToken.None);
        Assert.Equal("Think Default", headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Thinking);

        await headless.Session.SubmitAsync("/thinking medium", CancellationToken.None);
        Assert.Equal("Think Medium", headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Thinking);
        await headless.Session.SubmitAsync("/model first", CancellationToken.None);
        Assert.Equal("Think High", headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.Thinking);

        var saved = new DiskSettingsStore(headless.Home).Load();
        Assert.Equal(
            ThinkingSelection.Parse("high"),
            saved.ThinkingSelections[new ThinkingSelectionKey(provider.Name, "first")]);
        Assert.Equal(
            ThinkingSelection.Parse("medium"),
            saved.ThinkingSelections[new ThinkingSelectionKey(provider.Name, "second")]);
    }

    [Fact]
    public async Task Context_RebuildsTheClientWithTheFittedOutputCap()
    {
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>
            {
                ["model"] = new(1_000_000, maxTokens: 128_000, contextWindows: [272_000, 1_000_000])
            },
            requiresApiKey: false);
        var settings = new HarnessSettings(
            provider.Name,
            "model",
            ApprovalMode.Default,
            0.8,
            HostDefaults.CreateCatalog().Overlay([provider]));
        using var headless = new HeadlessSession(new ScriptedStreamingClient(), settings: settings);
        await headless.Session.StartAsync(CancellationToken.None);
        Assert.Equal(FittedOutput(272_000), headless.ChatPlugin.OutputCaps[^1]);

        await headless.Session.SubmitAsync("/context", CancellationToken.None);
        Assert.Equal(FittedOutput(1_000_000), headless.ChatPlugin.OutputCaps[^1]);

        await headless.Session.SubmitAsync("/context 272k", CancellationToken.None);
        Assert.Equal(FittedOutput(272_000), headless.ChatPlugin.OutputCaps[^1]);

        static int FittedOutput(int window) => ContextAccountant.OutputTokens(window, 0.8, 128_000);
    }

    [Fact]
    public async Task Context_DuringAnActiveTurnAppliesWhenTheTurnEnds()
    {
        var client = new BlockingStreamingClient();
        using var headless = new HeadlessSession(client, settings: Settings());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.Session.SubmitAsync("hi", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        await headless.Session.SubmitAsync("/context 1m", CancellationToken.None);
        Assert.Equal(1000000, headless.Session.PendingSettings.ContextWindow);
        Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note => note.Text == "Context  1M  Applies next turn");
        headless.Session.TryInterrupt();
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
        Assert.Equal(272000, headless.Observer.Events.OfType<TurnFinished>().Single().ContextWindow);
        Assert.Equal(1000000, headless.Observer.Events.OfType<ChromeChanged>().Last().Chrome.ContextWindow);
        Assert.True(headless.Session.PendingSettings.IsEmpty);
    }

    [Fact]
    public async Task Context_LoweringBudgetCompactsBeforeTheNextRequestAndKeepsArchive()
    {
        var head = "EARLIER-CONTENT" + new string('a', 840_000);
        var tail = "RECENT-CONTENT" + new string('b', 60_000);
        var resume = new SessionDocument
        {
            Items =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = head },
                new SessionItemDocument { Kind = "message", Role = "assistant", Text = "old answer" },
                new SessionItemDocument { Kind = "message", Role = "user", Text = tail }
            ]
        };
        var client = new CompactingClient();
        var settings = Settings();
        using var headless = new HeadlessSession(client, resume,
            settings: settings.WithContextWindow(settings.Provider, settings.Model, 1000000));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/context 272k", CancellationToken.None);
        Assert.Equal(0, client.Summaries);
        await headless.RunTurnAsync("continue");

        Assert.Equal(1, client.Summaries);
        var messages = client.StreamRequest!.Items.OfType<ChatMessage>().ToArray();
        Assert.DoesNotContain(messages, item => item.Text.Contains("EARLIER-CONTENT", StringComparison.Ordinal));
        Assert.Contains(messages, item => item.Text == tail);
        Assert.Contains(headless.ReadSaved().Archive!, item => item.Text == head);
        Assert.Equal(TurnStopReason.Completed, headless.Observer.Events.OfType<TurnFinished>().Single().Result.StopReason);
    }

    [Fact]
    public async Task ReportedUsage_KeepsAnOverestimatedReplyFromCompacting()
    {
        // About 25,000 estimated tokens against a 24,000 token limit, but the provider counted 1,000.
        var client = new ReportingClient(new TokenUsage(900, 100), new string('x', 100_000));
        using var headless = new HeadlessSession(client, settings: NarrowSettings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("continue");

        Assert.Equal(0, client.Summaries);
        Assert.Equal(
            TurnStopReason.Completed,
            headless.Observer.Events.OfType<TurnFinished>().Single().Result.StopReason);
    }

    [Fact]
    public async Task Fork_WithLargeResponsesReplayState_SendsFirstMessageWithoutCompacting()
    {
        const int reportedInputTokens = 9_000;
        const int reportedOutputTokens = 100;
        const int replayCharacters = 160_000;
        const string stateFormat = "openai.responses.reasoning";
        var state = System.Text.Encoding.UTF8.GetBytes(
            "{\"type\":\"reasoning\",\"encrypted_content\":\"" + new string('x', replayCharacters) + "\"}");
        var resume = new SessionDocument
        {
            Usage = new SessionUsageDocument
            {
                InputTokenCount = reportedInputTokens,
                OutputTokenCount = reportedOutputTokens
            },
            Items =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = "earlier question" },
                new SessionItemDocument
                {
                    Kind = "reasoning", StateFormat = stateFormat, StateData = Convert.ToBase64String(state)
                },
                new SessionItemDocument { Kind = "message", Role = "assistant", Text = "earlier answer" }
            ]
        };
        var client = new CompactingClient();
        using var headless = new HeadlessSession(client, resume, settings: NarrowSettings());
        await headless.Session.StartAsync(CancellationToken.None);

        var sourceId = headless.Session.SessionId;
        await headless.Session.SubmitAsync("/fork", CancellationToken.None);
        var forkId = headless.Session.SessionId;
        Assert.NotEqual(sourceId, forkId);
        await headless.RunTurnAsync("continue");

        Assert.Equal(TurnStopReason.Completed, headless.Observer.Events.OfType<TurnFinished>().Single().Result.StopReason);
        Assert.Empty(headless.Observer.Events.OfType<CompactionStarted>());
        Assert.Equal(forkId, headless.Session.SessionId);
        var replay = Assert.Single(client.StreamRequest!.Items.OfType<ChatReasoningItem>());
        Assert.Equal(stateFormat, replay.Content.State!.Format);
        Assert.Equal(state, replay.Content.State.Data.ToArray());
    }

    [Fact]
    public async Task EstimatedReply_CompactsWhenTheEndpointReportsNoUsage()
    {
        var client = new ReportingClient(null, new string('x', 100_000));
        using var headless = new HeadlessSession(client, settings: NarrowSettings());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.RunTurnAsync("continue");

        Assert.Equal(1, client.Summaries);
    }

    [Fact]
    public async Task AutomaticCompaction_HidesTheSummaryByDefault()
    {
        var notes = await CompactAutomatically(showSummary: false);

        Assert.Contains(notes, note => note == "Compacted context");
        Assert.DoesNotContain(
            notes,
            note => note.Contains("Earlier facts retained", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AutomaticCompaction_PrintsTheSummaryWhenConfigured()
    {
        var notes = await CompactAutomatically(showSummary: true);
        var compacted = Array.IndexOf(notes, "Compacted context");
        var summary = Array.FindIndex(
            notes,
            note => note.Contains("Earlier facts retained", StringComparison.Ordinal));

        Assert.True(compacted >= 0);
        Assert.True(summary > compacted);
    }

    [Theory]
    [InlineData("/fork")]
    [InlineData("/title Changed")]
    public async Task Compaction_SessionCommandIsRefusedAndDoesNotSendText(string command)
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var sessionId = headless.Session.SessionId;

        headless.Session.Enqueue(command);
        headless.Session.Enqueue(string.Empty);
        Assert.False(compacting.IsCompleted);
        client.Release();
        var quit = await Finish(compacting);

        Assert.False(quit);
        Assert.Equal(sessionId, headless.Session.SessionId);
        Assert.Contains(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text == "Finish the current turn before using " + command.Split(' ')[0] + ".");
        Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note => note.Text == "Compacted context");
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<UserMessageSent>(),
            user => user.Text.Contains(command, StringComparison.Ordinal));
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<QueueChanged>(),
            queue => queue.Items.Contains(command));
        Assert.False(headless.Session.TurnActive);
        var history = new CrystalCode.Engine.Home.PromptHistoryStore(headless.Home, headless.WorkspacePath);
        Assert.Contains(command, await history.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Compaction_StatusRunsImmediatelyInsteadOfSendingText()
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        headless.Session.Enqueue("/status");
        Assert.False(compacting.IsCompleted);
        Assert.Contains(headless.Observer.Events, static item => item is StatusReported);
        client.Release();
        await Finish(compacting);

        Assert.Contains(headless.Observer.Events.OfType<NoteWritten>(), note => note.Text == "Compacted context");
        Assert.DoesNotContain(
            headless.Observer.Events.OfType<UserMessageSent>(),
            user => user.Text.Contains("/status", StringComparison.Ordinal));
        Assert.False(headless.Session.TurnActive);
    }

    [Fact]
    public async Task Compaction_AppliesPendingExtendedApprovalAfterTheSummary()
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await headless.Session.SubmitAsync("/approval extended trigger medium", CancellationToken.None);
            await headless.Session.EnqueueAsync("/approval extended trigger high", CancellationToken.None);
            await headless.Session.EnqueueAsync("/compact summary off", CancellationToken.None);

            Assert.Equal("high", headless.Session.PendingSettings.ExtendedApprovalTrigger);
            Assert.DoesNotContain("\"trigger\"", File.ReadAllText(headless.Home.ConfigPath), StringComparison.Ordinal);
        }
        finally
        {
            client.Release();
            await Finish(compacting);
        }

        Assert.True(headless.Session.PendingSettings.IsEmpty);
        Assert.Contains("\"trigger\": \"high\"", File.ReadAllText(headless.Home.ConfigPath), StringComparison.Ordinal);
        Assert.False(Assert.Single(headless.Observer.Events.OfType<CompactionFinished>()).Shown);
    }

    [Fact]
    public async Task Compaction_QuitCancelsAndExits()
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        headless.Session.Enqueue("/quit");
        var quit = await Finish(compacting);

        Assert.True(quit);
        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text == "Compaction cancelled");
        Assert.False(headless.Session.TurnActive);
        var started = Assert.Single(headless.Observer.Events.OfType<CompactionStarted>());
        var finished = Assert.Single(headless.Observer.Events.OfType<CompactionFinished>());
        Assert.Equal(started.Id, finished.Id);
        Assert.Equal("cancelled", finished.Status);
        Assert.Null(finished.Summary);
    }

    [Fact]
    public async Task Compaction_PublishesStartedAndFinishedWithOneId()
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var started = Assert.Single(headless.Observer.Events.OfType<CompactionStarted>());
        Assert.Empty(headless.Observer.Events.OfType<CompactionFinished>());

        client.Release();
        await Finish(compacting);

        var finished = Assert.Single(headless.Observer.Events.OfType<CompactionFinished>());
        Assert.True(started.Manual);
        Assert.StartsWith("compaction-", started.Id, StringComparison.Ordinal);
        Assert.Equal(started.Id, finished.Id);
        Assert.Equal("completed", finished.Status);
    }

    [Fact]
    public async Task CompactionInsideTurn_ForkIsRefusedWithoutCancellingTheTurn()
    {
        var client = new GatedSummaryClient();
        using var headless = OpenLargeSession(client);
        await headless.Session.StartAsync(CancellationToken.None);
        var sessionId = headless.Session.SessionId;
        var started = headless.Session.SubmitAsync("continue", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));
        // The summary client is signaled inside ExecuteTurnAsync, before
        // StartTurnAsync stores TurnTask. Another core can observe Started first.
        var turn = await WaitForTurnAsync(headless.Session);

        var refused = await headless.Session.SubmitAsync("/fork", CancellationToken.None);
        Assert.False(refused);
        Assert.Same(turn, headless.Session.TurnTask);
        Assert.False(turn.IsCompleted);
        Assert.Equal(sessionId, headless.Session.SessionId);
        Assert.Contains(
            headless.Observer.Events.OfType<ErrorWritten>(),
            error => error.Text == "Finish the current turn before using /fork.");
        Assert.True(headless.Session.TurnActive);

        client.Release();
        await Finish(started);
        await headless.Session.TurnTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
        Assert.Equal(sessionId, headless.Session.SessionId);
    }

    [Fact]
    public async Task Compaction_BlankEnterStillSendsQueuedText()
    {
        var client = new GatedSummaryClient();
        using var headless = await OpenReadyToCompactAsync(client);
        var compacting = headless.Session.SubmitAsync("/compact", CancellationToken.None);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(10));

        headless.Session.Enqueue("follow up");
        headless.Session.Enqueue("   ");
        await Finish(compacting);

        Assert.Contains(
            headless.Observer.Events.OfType<UserMessageSent>(),
            user => user.Text == "follow up");
        Assert.Contains(
            headless.Observer.Events.OfType<NoteWritten>(),
            note => note.Text == "Compaction cancelled");
        Assert.True(headless.Session.TurnActive);
        await headless.Session.TurnTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await headless.Session.CompleteTurnAsync(CancellationToken.None);
    }

    private static async Task<HeadlessSession> OpenReadyToCompactAsync(GatedSummaryClient client)
    {
        var headless = new HeadlessSession(client, settings: NarrowSettings());
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("hello");
        await headless.RunTurnAsync("second");
        return headless;
    }

    private static HeadlessSession OpenLargeSession(IStreamingChatClient client)
    {
        var head = "EARLIER-CONTENT" + new string('x', 98_000);
        var resume = new SessionDocument
        {
            Items =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = head },
                new SessionItemDocument { Kind = "message", Role = "assistant", Text = "old answer" },
                new SessionItemDocument { Kind = "message", Role = "user", Text = "recent turn" }
            ]
        };
        return new HeadlessSession(client, resume, settings: NarrowSettings());
    }

    private static async Task<bool> Finish(Task<bool> work)
    {
        var completed = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(work, completed);
        return await work;
    }

    private static async Task<Task> WaitForTurnAsync(CodingSession session)
    {
        var started = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5))
        {
            if (session.TurnTask is { } turn)
            {
                return turn;
            }

            await Task.Delay(1);
        }

        throw new Xunit.Sdk.XunitException("The turn was not published.");
    }

    private static async Task<string[]> CompactAutomatically(bool showSummary)
    {
        var head = "EARLIER-CONTENT" + new string('x', 98_000);
        var resume = new SessionDocument
        {
            Items =
            [
                new SessionItemDocument { Kind = "message", Role = "user", Text = head },
                new SessionItemDocument { Kind = "message", Role = "assistant", Text = "old answer" },
                new SessionItemDocument { Kind = "message", Role = "user", Text = "recent turn" }
            ]
        };
        var settings = NarrowSettings();
        if (showSummary)
        {
            settings = settings.WithShowAutomaticCompactionSummary(true);
        }

        using var headless = new HeadlessSession(new CompactingClient(), resume, settings: settings);
        await headless.Session.StartAsync(CancellationToken.None);
        await headless.RunTurnAsync("continue");
        Assert.Equal(
            new CompactionLimits(NarrowContextWindow, threshold: NarrowCompactionThreshold).SummaryOutputCap(),
            Assert.Single(headless.ChatPlugin.OutputCaps, cap => cap is not null));
        Assert.Equal(
            TurnStopReason.Completed,
            headless.Observer.Events.OfType<TurnFinished>().Single().Result.StopReason);
        return [.. headless.Observer.Events.OfType<NoteWritten>().Select(note => note.Text)];
    }

    private static HarnessSettings NarrowSettings()
    {
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings> { ["model"] = new(NarrowContextWindow) },
            requiresApiKey: false);
        return new HarnessSettings(
            provider.Name,
            "model",
            ApprovalMode.Default,
            NarrowCompactionThreshold,
            HostDefaults.CreateCatalog().Overlay([provider]));
    }

    private sealed class ReportingClient(TokenUsage? usage, string reply) : IStreamingChatClient
    {
        public int Summaries { get; private set; }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            List<ChatStreamEvent> events = [new ChatTextDelta(0, 0, ChatRole.Assistant, reply)];
            if (usage is not null)
            {
                events.Add(new ChatUsageReceived(usage));
            }

            events.Add(new ChatCandidateCompleted(0, FinishReason.Stop));
            return new ScriptedStreamingClient(events).StreamAsync(request, cancellationToken);
        }

        public Task<ChatResponse> CompleteAsync(ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Summaries++;
            return Task.FromResult(new ChatResponse([
                new ChatCandidate([new ChatMessage(ChatRole.Assistant, CompactionTestSummary.Create("Earlier facts retained."))], FinishReason.Stop)
            ]));
        }
    }

    private sealed class CompactingClient : IStreamingChatClient
    {
        public int Summaries { get; private set; }

        public ChatRequest? StreamRequest { get; private set; }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            StreamRequest = request;
            return new ScriptedStreamingClient([
                new ChatTextDelta(0, 0, ChatRole.Assistant, "done"),
                new ChatCandidateCompleted(0, FinishReason.Stop)
            ]).StreamAsync(request, cancellationToken);
        }

        public Task<ChatResponse> CompleteAsync(ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Summaries++;
            return Task.FromResult(new ChatResponse([
                new ChatCandidate([new ChatMessage(ChatRole.Assistant, CompactionTestSummary.Create("Earlier facts retained."))], FinishReason.Stop)
            ]));
        }
    }

    /// <summary>
    /// The first summary waits until <see cref="Release"/> or cancellation.
    /// Later summaries return immediately so a follow-up turn can finish.
    /// </summary>
    private sealed class GatedSummaryClient : IStreamingChatClient
    {
        private readonly TaskCompletionSource _started =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _gate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _completions;

        public Task Started => _started.Task;

        public void Release() => _gate.TrySetResult();

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            return new ScriptedStreamingClient([
                new ChatTextDelta(0, 0, ChatRole.Assistant, "done"),
                new ChatCandidateCompleted(0, FinishReason.Stop)
            ]).StreamAsync(request, cancellationToken);
        }

        public async Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _completions) > 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Summary();
            }

            var gate = _gate;
            using var registration = cancellationToken.Register(
                static state => ((TaskCompletionSource)state!).TrySetResult(),
                gate);
            if (cancellationToken.IsCancellationRequested)
            {
                gate.TrySetResult();
            }

            _started.TrySetResult();
            await gate.Task;
            cancellationToken.ThrowIfCancellationRequested();
            return Summary();
        }

        private static ChatResponse Summary() =>
            new([
                new ChatCandidate(
                    [new ChatMessage(ChatRole.Assistant, CompactionTestSummary.Create("Earlier facts retained."))],
                    FinishReason.Stop)
            ]);
    }

    private static HarnessSettings Settings()
    {
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>
            {
                ["model"] = new(1000000, contextWindows: [272000, 1000000]),
                ["small"] = new(128000)
            },
            requiresApiKey: false);
        return new HarnessSettings(provider.Name, "model", ApprovalMode.Default, 0.8,
            HostDefaults.CreateCatalog().Overlay([provider]));
    }
}
