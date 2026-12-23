using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Approvals;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tests.Tools.Questions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class CodingSessionApprovalModelTests
{
    private const string AllowReview =
        """
        {
          "outcome": "allow",
          "risk_level": "low",
          "user_authorization": "high",
          "rationale": "The task asked for this file."
        }
        """;

    [Fact]
    public async Task Commands_ShowSelectAndToggleTheApprovalModel()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/approval model", CancellationToken.None);
        Assert.Equal("Approval model  Off", LastNote(headless));

        await headless.Session.SubmitAsync("/approval model on", CancellationToken.None);
        Assert.Equal("Set an approval model before turning it on.", LastError(headless));

        await headless.Session.SubmitAsync("/approval model missing", CancellationToken.None);
        Assert.Contains("/approval model", LastError(headless), StringComparison.Ordinal);
        Assert.DoesNotContain("Pass /model", LastError(headless), StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/approval model model", CancellationToken.None);
        Assert.Equal("Approval model  On  scripted  model", LastNote(headless));
        Assert.Equal("scripted / model", await ReportedApprovalModelAsync(headless));

        await headless.Session.SubmitAsync("/approval model off", CancellationToken.None);
        Assert.Equal("Approval model  Off  scripted  model", LastNote(headless));
        Assert.Null(await ReportedApprovalModelAsync(headless));

        await headless.Session.SubmitAsync("/approval model on extra", CancellationToken.None);
        Assert.Equal(
            "Approval model is on or off, or a provider and model.",
            LastError(headless));
    }

    [Fact]
    public async Task Commands_SetAndCycleTheApprovalThinkingGear()
    {
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: HeadlessSession.ScriptedSettings(thinking: true));
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/approval thinking low", CancellationToken.None);
        Assert.Equal(
            "Set an approval model before changing its thinking gear.",
            LastError(headless));

        await headless.Session.SubmitAsync("/approval model model", CancellationToken.None);
        await headless.Session.SubmitAsync("/approval thinking", CancellationToken.None);
        Assert.Equal("Approval thinking  Off", LastNote(headless));

        await headless.Session.SubmitAsync("/approval thinking", CancellationToken.None);
        Assert.Equal("Approval thinking  Low", LastNote(headless));

        await headless.Session.SubmitAsync("/approval thinking", CancellationToken.None);
        Assert.Equal("Approval thinking  High", LastNote(headless));

        await headless.Session.SubmitAsync("/approval thinking", CancellationToken.None);
        Assert.Equal("Approval thinking  Default", LastNote(headless));

        await headless.Session.SubmitAsync("/approval thinking high", CancellationToken.None);
        Assert.Equal("Approval thinking  High", LastNote(headless));
        Assert.Contains(
            "\"thinkingEffort\": \"high\"",
            File.ReadAllText(headless.Home.ConfigPath),
            StringComparison.Ordinal);

        await headless.Session.SubmitAsync("/approval model model", CancellationToken.None);
        Assert.Equal(
            "Approval model  On  scripted  model  ·  Think High",
            LastNote(headless));

        var menu = headless.Observer.Events.OfType<SlashCommandsChanged>().Last().Commands;
        var approval = menu.Single(item => item.Name == "approval");
        var modelArgument = approval.ArgumentOptions.Single(item => item.Name == "model");
        Assert.Contains(modelArgument.ArgumentOptions, item => item.Name == "on");
        Assert.Contains(modelArgument.ArgumentOptions, item => item.Name == "off");
        Assert.Contains(modelArgument.ArgumentOptions, item => item.Name == "model");
        var thinkingArgument = approval.ArgumentOptions.Single(item => item.Name == "thinking");
        Assert.Contains(thinkingArgument.ArgumentOptions, item => item.Name == "high");

        await headless.Session.SubmitAsync("/approval thinking maximum", CancellationToken.None);
        Assert.Equal(
            "Thinking effort 'maximum' is not available for the approval model.",
            LastError(headless));

        var status = await ReportedStatusAsync(headless);
        Assert.Equal("scripted / model", status.ApprovalModel);
        Assert.Equal("Think High", status.ApprovalThinking);
    }

    [Fact]
    public async Task Commands_RejectApprovalThinkingForAModelWithoutThinking()
    {
        using var headless = new HeadlessSession(new ScriptedStreamingClient());
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/approval model model", CancellationToken.None);
        await headless.Session.SubmitAsync("/approval thinking low", CancellationToken.None);

        Assert.Equal("The approval model does not support thinking.", LastError(headless));
    }

    [Fact]
    public async Task Commands_RejectOffWhenTheApprovalModelCannotDisableThinking()
    {
        var model = new ModelSettings(
            200_000,
            thinking: true,
            thinkingEfforts: ["low", "high"],
            thinkingCanDisable: false);
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ScriptedChatPlugin.Protocol,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings> { ["model"] = model });
        var settings = new HarnessSettings(
            provider.Name,
            "model",
            ApprovalMode.Default,
            0.8,
            HostDefaults.CreateCatalog().Overlay([provider]));
        using var headless = new HeadlessSession(
            new ScriptedStreamingClient(),
            settings: settings);
        await headless.Session.StartAsync(CancellationToken.None);

        await headless.Session.SubmitAsync("/approval model model", CancellationToken.None);
        await headless.Session.SubmitAsync("/approval thinking off", CancellationToken.None);

        Assert.Equal("The approval model cannot disable thinking.", LastError(headless));
    }

    [Fact]
    public async Task Review_UsesTheApprovalModelAndKeepsItAcrossWorkModelChanges()
    {
        var outside = Path.Combine(Path.GetTempPath(), "crystal-approval-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(outside, "outside-text");
        var work = new CountingClient(ToolRound(outside), TextRound("Read it."));
        var reviewer = new CountingClient();
        var other = new CountingClient(ToolRound(outside), TextRound("Read it again."));
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var observer = new RecordingSessionObserver();
        var approvals = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var session = Open(
            Settings(enabled: true),
            new Dictionary<string, IStreamingChatClient>
            {
                ["work"] = work,
                ["reviewer"] = reviewer,
                ["other"] = other
            },
            home,
            workspace,
            observer,
            approvals);
        try
        {
            await session.StartAsync(CancellationToken.None);
            await RunTurnAsync(session, "Read the outside file.");

            Assert.Equal(1, reviewer.CompleteCount);
            Assert.Equal(0, reviewer.StreamCount);
            Assert.Equal(0, work.CompleteCount);
            Assert.Equal(2, work.StreamCount);
            Assert.Equal(ReasoningMode.Automatic, reviewer.LastComplete?.Reasoning?.Mode);
            Assert.Equal(ReasoningMode.Enabled, work.LastStream?.Reasoning?.Mode);
            Assert.Equal(ReasoningEffort.High, work.LastStream?.Reasoning?.Effort);
            Assert.Equal(0, approvals.Count);
            Assert.Equal(1, approvals.ReviewCount);
            Assert.Contains(
                "outside-text",
                observer.Events.OfType<ToolResultsReceived>().Single().Results.Single().Text,
                StringComparison.Ordinal);

            await session.SubmitAsync("/model other", CancellationToken.None);
            observer.Clear();
            await RunTurnAsync(session, "Read it once more.");

            Assert.Equal(2, reviewer.CompleteCount);
            Assert.Equal(0, reviewer.StreamCount);
            Assert.Equal(2, work.StreamCount);
            Assert.Equal(0, work.CompleteCount);
            Assert.Equal(2, other.StreamCount);
            Assert.Equal(0, other.CompleteCount);
            Assert.Equal(ReasoningMode.Automatic, reviewer.LastComplete?.Reasoning?.Mode);
        }
        finally
        {
            session.Close();
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task Review_FollowsTheWorkModelWhileTheApprovalModelIsOff()
    {
        var outside = Path.Combine(Path.GetTempPath(), "crystal-approval-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(outside, "outside-text");
        var work = new CountingClient(ToolRound(outside), TextRound("Read it."));
        var reviewer = new CountingClient();
        var other = new CountingClient(ToolRound(outside), TextRound("Read it again."));
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var observer = new RecordingSessionObserver();
        var approvals = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var session = Open(
            Settings(enabled: false),
            new Dictionary<string, IStreamingChatClient>
            {
                ["work"] = work,
                ["reviewer"] = reviewer,
                ["other"] = other
            },
            home,
            workspace,
            observer,
            approvals);
        try
        {
            await session.StartAsync(CancellationToken.None);
            await RunTurnAsync(session, "Read the outside file.");

            Assert.Equal(0, reviewer.CompleteCount);
            Assert.Equal(0, reviewer.StreamCount);
            Assert.Equal(1, work.CompleteCount);
            Assert.Equal(ReasoningMode.Enabled, work.LastComplete?.Reasoning?.Mode);
            Assert.Equal(ReasoningEffort.High, work.LastComplete?.Reasoning?.Effort);

            await session.SubmitAsync("/model other", CancellationToken.None);
            await RunTurnAsync(session, "Read it once more.");

            Assert.Equal(1, work.CompleteCount);
            Assert.Equal(1, other.CompleteCount);
            Assert.Equal(0, reviewer.CompleteCount);
        }
        finally
        {
            session.Close();
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task Context_KeepsTheApprovalModelBudgetApartFromTheSession()
    {
        var outside = Path.Combine(Path.GetTempPath(), "crystal-approval-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(outside, "outside-text");
        var client = new CountingClient(ToolRound(outside), TextRound("Read it."));
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var observer = new RecordingSessionObserver();
        var plugins = new PluginRegistry();
        plugins.Add(new WorkspaceToolsPlugin());
        var routing = new RoutingPlugin(new Dictionary<string, IStreamingChatClient> { ["work"] = client });
        plugins.Add(routing);
        var session = CodingSession.Create(
            BudgetSettings(),
            new DiskSettingsStore(home.Home),
            new CredentialStore(home.Home),
            home.Home,
            workspace.Path,
            new SessionFrontEnd(
                observer,
                new RecordingApprovalPrompt(ApprovalChoice.Deny),
                new FixedUserPrompt("unused"),
                new DecliningSessionChooser(),
                new ScriptedTrustPrompt(accept: false)),
            plugins);
        try
        {
            await session.StartAsync(CancellationToken.None);
            await RunTurnAsync(session, "Read the outside file.");
            Assert.Contains(Fitted(272_000), routing.OutputCaps);
            var beforeContext = routing.OutputCaps.Count;

            await session.SubmitAsync("/context", CancellationToken.None);

            // Only the session client follows /context; the approval model keeps its own budget.
            Assert.Equal(beforeContext + 1, routing.OutputCaps.Count);
            Assert.Equal(Fitted(1_000_000), routing.OutputCaps[^1]);

            await session.SubmitAsync("/approval context 1m", CancellationToken.None);
            await RunTurnAsync(session, "Read the outside file.");
            Assert.Equal(Fitted(1_000_000), routing.OutputCaps[^1]);
            Assert.Contains(
                observer.Events.OfType<NoteWritten>(),
                static note => note.Text == "Approval context  1M");
        }
        finally
        {
            session.Close();
            File.Delete(outside);
        }

        static int Fitted(int window) => ContextAccountant.OutputTokens(window, 0.8, 128_000);
    }

    [Fact]
    public async Task Review_UsesTheConfiguredApprovalThinkingGear()
    {
        var outside = Path.Combine(Path.GetTempPath(), "crystal-approval-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(outside, "outside-text");
        var work = new CountingClient(ToolRound(outside), TextRound("Read it."));
        var reviewer = new CountingClient();
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var observer = new RecordingSessionObserver();
        var approvals = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var session = Open(
            Settings(enabled: true, approvalThinking: ThinkingSelection.Parse("high")),
            new Dictionary<string, IStreamingChatClient>
            {
                ["work"] = work,
                ["reviewer"] = reviewer
            },
            home,
            workspace,
            observer,
            approvals);
        try
        {
            await session.StartAsync(CancellationToken.None);
            await RunTurnAsync(session, "Read the outside file.");

            Assert.Equal(1, reviewer.CompleteCount);
            Assert.Equal(0, reviewer.StreamCount);
            Assert.Equal(ReasoningMode.Enabled, reviewer.LastComplete?.Reasoning?.Mode);
            Assert.Equal(ReasoningEffort.High, reviewer.LastComplete?.Reasoning?.Effort);
        }
        finally
        {
            session.Close();
            File.Delete(outside);
        }
    }

    [Theory]
    [InlineData("/promptset --reload")]
    [InlineData("/promptattach reload")]
    public async Task Review_ReloadUsesTheUpdatedSystemAndUserPrompts(string command)
    {
        using var outside = new TemporaryWorkspace();
        var path = Path.Combine(outside.Path, "sample.txt");
        await File.WriteAllTextAsync(path, "outside-text");
        var work = new CountingClient(ToolRound(path), TextRound("First."), ToolRound(path), TextRound("Second."));
        var reviewer = new CountingClient();
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var prompts = Directory.CreateDirectory(home.Home.PromptsDirectory);
        var system = Path.Combine(prompts.FullName, "review.md");
        var user = Path.Combine(prompts.FullName, "review.user.md");
        await File.WriteAllTextAsync(system, "Original review system.");
        await File.WriteAllTextAsync(user, "Original review user.");
        var session = Open(Settings(enabled: true), new Dictionary<string, IStreamingChatClient>
        {
            ["work"] = work,
            ["reviewer"] = reviewer
        }, home, workspace, new RecordingSessionObserver(), new RecordingApprovalPrompt(ApprovalChoice.Deny));
        try
        {
            await session.StartAsync(CancellationToken.None);
            await RunTurnAsync(session, "First request.");
            var first = reviewer.LastComplete!.Items.OfType<ChatMessage>().ToArray();
            Assert.Equal("Original review system.", first.Single(message => message.Role == ChatRole.System).Text);
            Assert.Equal("Original review user.", first.Single(message => message.Role == ChatRole.User).Text);

            await File.WriteAllTextAsync(system, "Updated review system.");
            await File.WriteAllTextAsync(user, "Updated review user.");
            await session.SubmitAsync(command, CancellationToken.None);
            await RunTurnAsync(session, "Second request.");

            Assert.Equal(2, reviewer.CompleteCount);
            var updated = reviewer.LastComplete!.Items.OfType<ChatMessage>().ToArray();
            Assert.Equal("Updated review system.", updated.Single(message => message.Role == ChatRole.System).Text);
            Assert.Equal("Updated review user.", updated.Single(message => message.Role == ChatRole.User).Text);
        }
        finally
        {
            session.Close();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Review_ThinkingChangeAppliesBeforeTheQueuedTurn(bool pumpInput)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var outside = new TemporaryWorkspace();
        var path = Path.Combine(outside.Path, "sample.txt");
        await File.WriteAllTextAsync(path, "outside-text");
        var work = new CountingClient(ToolRound(path), TextRound("First."), ToolRound(path), TextRound("Second."))
        {
            FirstStreamGate = release.Task
        };
        var reviewer = new CountingClient();
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var observer = new RecordingSessionObserver();
        var session = Open(
            Settings(enabled: true),
            new Dictionary<string, IStreamingChatClient>
            {
                ["work"] = work,
                ["reviewer"] = reviewer
            },
            home,
            workspace,
            observer,
            new RecordingApprovalPrompt(ApprovalChoice.Deny));
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            await session.StartAsync(CancellationToken.None);
            await session.SubmitAsync("First prompt", CancellationToken.None);

            const string command = "/approval thinking medium";
            if (pumpInput)
            {
                await session.EnqueueAsync(command, CancellationToken.None);
            }
            else
            {
                await session.SubmitAsync(command, CancellationToken.None);
            }

            await session.SubmitAsync("/status", CancellationToken.None);
            var status = observer.Events.OfType<StatusReported>().Last().Status;
            Assert.Equal("Think Default", status.ApprovalThinking);
            Assert.Equal("medium", status.Pending!.ApprovalThinking);
            Assert.False(File.Exists(home.Home.ConfigPath));
            await session.SubmitQuickPromptAsync("Second prompt", queueOnly: true, CancellationToken.None);

            release.TrySetResult();
            await session.TurnTask!.WaitAsync(timeout);
            Assert.Equal(1, reviewer.CompleteCount);
            Assert.Equal(ReasoningMode.Automatic, reviewer.LastComplete?.Reasoning?.Mode);

            await session.CompleteTurnAsync(CancellationToken.None);
            Assert.True(session.PendingSettings.IsEmpty);
            Assert.Contains("\"thinkingEffort\": \"medium\"", File.ReadAllText(home.Home.ConfigPath), StringComparison.Ordinal);
            await session.TurnTask!.WaitAsync(timeout);
            Assert.Equal(2, reviewer.CompleteCount);
            Assert.Equal(ReasoningMode.Enabled, reviewer.LastComplete?.Reasoning?.Mode);
            Assert.Equal(ReasoningEffort.Medium, reviewer.LastComplete?.Reasoning?.Effort);
            await session.CompleteTurnAsync(CancellationToken.None);
        }
        finally
        {
            release.TrySetResult();
            session.Close();
        }
    }

    [Fact]
    public void Create_FailsWhenTheEnabledApprovalModelHasNoCredential()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        var catalog = new ProviderCatalog(
        [
            ScriptedProvider(),
            new ProviderDefinition(
                new ProviderName("gated"),
                ProviderProtocol.OpenAI,
                new Uri("https://example.invalid/v1/"),
                new Dictionary<string, ModelSettings> { ["gated"] = ThinkingModel() },
                apiKeyEnvironment: "ZZ_CRYSTAL_APPROVAL_MODEL_TEST_KEY",
                requiresApiKey: true)
        ]);
        var settings = new HarnessSettings(
            new ProviderName("scripted"),
            "work",
            ApprovalMode.Review,
            0.8,
            catalog,
            thinkingEffort: ThinkingSelection.Parse("high"),
            skills: false,
            externalTools: false,
            approvalModel: new ApprovalModelSettings(true, "gated", "gated"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            Open(
                settings,
                new Dictionary<string, IStreamingChatClient>
                {
                    ["work"] = new CountingClient(),
                    ["gated"] = new CountingClient()
                },
                home,
                workspace,
                new RecordingSessionObserver(),
                new RecordingApprovalPrompt(ApprovalChoice.Deny)));

        Assert.Contains("Missing API key", exception.Message, StringComparison.Ordinal);
    }

    private static HarnessSettings Settings(
        bool enabled,
        ThinkingSelection? approvalThinking = null)
    {
        var selection = new ApprovalModelSettings(
            enabled,
            "scripted",
            "reviewer",
            approvalThinking);
        return new HarnessSettings(
            new ProviderName("scripted"),
            "work",
            ApprovalMode.Review,
            0.8,
            new ProviderCatalog([ScriptedProvider()]),
            thinkingEffort: ThinkingSelection.Parse("high"),
            skills: false,
            externalTools: false,
            approvalModel: selection);
    }

    private static HarnessSettings BudgetSettings()
    {
        var provider = new ProviderDefinition(
            new ProviderName("scripted"),
            ProviderProtocol.Ollama,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>
            {
                ["work"] = new(
                    1_000_000,
                    maxTokens: 128_000,
                    contextWindows: [272_000, 1_000_000],
                    thinking: true,
                    thinkingEfforts: ["low", "high"])
            });
        return new HarnessSettings(
            provider.Name,
            "work",
            ApprovalMode.Review,
            0.8,
            new ProviderCatalog([provider]),
            thinkingEffort: ThinkingSelection.Parse("high"),
            skills: false,
            externalTools: false,
            approvalModel: new ApprovalModelSettings(true, "scripted", "work"));
    }

    private static ProviderDefinition ScriptedProvider() =>
        new(
            new ProviderName("scripted"),
            ProviderProtocol.Ollama,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings>
            {
                ["work"] = ThinkingModel(),
                ["reviewer"] = ThinkingModel(),
                ["other"] = ThinkingModel()
            });

    private static ModelSettings ThinkingModel() =>
        new(200_000, thinking: true, thinkingEfforts: ["low", "medium", "high"]);

    private static CodingSession Open(
        HarnessSettings settings,
        IReadOnlyDictionary<string, IStreamingChatClient> clients,
        TemporaryHome home,
        TemporaryWorkspace workspace,
        RecordingSessionObserver observer,
        RecordingApprovalPrompt approvals)
    {
        var plugins = new PluginRegistry();
        plugins.Add(new WorkspaceToolsPlugin());
        plugins.Add(new RoutingPlugin(clients));
        return CodingSession.Create(
            settings,
            new DiskSettingsStore(home.Home),
            new CredentialStore(home.Home),
            home.Home,
            workspace.Path,
            new SessionFrontEnd(
                observer,
                approvals,
                new FixedUserPrompt("unused"),
                new DecliningSessionChooser(),
                new ScriptedTrustPrompt(accept: false)),
            plugins);
    }

    private static async Task RunTurnAsync(CodingSession session, string text)
    {
        var quit = await session.SubmitAsync(text, CancellationToken.None);
        Assert.False(quit);
        if (session.TurnTask is { } turn)
        {
            await turn;
        }

        await session.CompleteTurnAsync(CancellationToken.None);
    }

    private static async Task<string?> ReportedApprovalModelAsync(HeadlessSession headless)
    {
        headless.Observer.Clear();
        var quit = await headless.Session.SubmitAsync("/status", CancellationToken.None);
        Assert.False(quit);
        return headless.Observer.Events.OfType<StatusReported>().Single().Status.ApprovalModel;
    }

    private static async Task<SessionStatus> ReportedStatusAsync(HeadlessSession headless)
    {
        headless.Observer.Clear();
        var quit = await headless.Session.SubmitAsync("/status", CancellationToken.None);
        Assert.False(quit);
        return headless.Observer.Events.OfType<StatusReported>().Single().Status;
    }

    private static string LastNote(HeadlessSession headless) =>
        headless.Observer.Events.OfType<NoteWritten>().Last().Text;

    private static string LastError(HeadlessSession headless) =>
        headless.Observer.Events.OfType<ErrorWritten>().Last().Text;

    private static ChatStreamEvent[] TextRound(string text) =>
    [
        new ChatTextDelta(0, 0, ChatRole.Assistant, text),
        new ChatCandidateCompleted(0, FinishReason.Stop)
    ];

    private static ChatStreamEvent[] ToolRound(string path)
    {
        var arguments = JsonSerializer.Serialize(new Dictionary<string, string> { ["path"] = path });
        return
        [
            JsonChatToolCallDelta(0, 0, "c1", "read", arguments),
            new ChatCandidateCompleted(0, FinishReason.ToolCalls)
        ];
    }

    private sealed class CountingClient : IStreamingChatClient
    {
        private readonly Queue<IReadOnlyList<ChatStreamEvent>> _rounds;

        public CountingClient(params IReadOnlyList<ChatStreamEvent>[] rounds)
        {
            _rounds = new Queue<IReadOnlyList<ChatStreamEvent>>(rounds);
        }

        public int StreamCount { get; private set; }

        public int CompleteCount { get; private set; }

        public ChatRequest? LastStream { get; private set; }

        public ChatRequest? LastComplete { get; private set; }

        public Task? FirstStreamGate { get; init; }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StreamCount++;
            LastStream = request;
            var events = _rounds.Count == 0
                ? Array.Empty<ChatStreamEvent>()
                : _rounds.Dequeue();
            return EnumerateAsync(events, StreamCount == 1 ? FirstStreamGate : null, cancellationToken);
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CompleteCount++;
            LastComplete = request;
            return Task.FromResult(
                new ChatResponse(
                [
                    new ChatCandidate(
                        [new ChatMessage(ChatRole.Assistant, AllowReview)],
                        FinishReason.Stop)
                ]));
        }

        private static async IAsyncEnumerable<ChatStreamEvent> EnumerateAsync(
            IReadOnlyList<ChatStreamEvent> events,
            Task? gate,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            if (gate is not null)
            {
                await gate.WaitAsync(cancellationToken);
            }

            foreach (var streamEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
                await Task.Yield();
            }
        }
    }

    private sealed class RoutingPlugin : IPlugin
    {
        private readonly RoutingFactory _factory;

        public RoutingPlugin(IReadOnlyDictionary<string, IStreamingChatClient> clients)
        {
            _factory = new RoutingFactory(clients);
        }

        public IReadOnlyList<int?> OutputCaps => _factory.OutputCaps;

        public string Name => "routing";

        public PluginContribution Contribute() =>
            new(clients: [_factory]);
    }

    private sealed class RoutingFactory : IChatClientFactory
    {
        private readonly IReadOnlyDictionary<string, IStreamingChatClient> _clients;

        public RoutingFactory(IReadOnlyDictionary<string, IStreamingChatClient> clients)
        {
            _clients = clients;
        }

        public List<int?> OutputCaps { get; } = [];

        public bool CanCreate(ProviderProtocol protocol) =>
            protocol == ProviderProtocol.Ollama;

        public IStreamingChatClient Create(HarnessSettings settings, string apiKey)
        {
            ArgumentNullException.ThrowIfNull(settings);
            OutputCaps.Add(settings.MaxOutputTokens);
            return _clients[settings.Model];
        }
    }
}
