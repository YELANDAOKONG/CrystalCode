using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Approvals;
using CrystalCode.Providers.DeepSeek;

using Xunit;

namespace CrystalCode.Engine.Tests.Compaction;

public sealed class ContextCompactorTests
{
    [Fact]
    public async Task CompactAsync_ReplacesOlderTurnsWithStructuredSummary()
    {
        var client = new FixedChatClient(StructuredSummary("Read then write App.cs."));
        var compactor = new ContextCompactor(client);
        var transcript = LongTranscript();

        var outcome = await compactor.CompactAsync(transcript, "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.DoesNotContain(
            outcome.Transcript,
            item => item is ChatMessage { Role.Value: "user", Text: "first" });
        Assert.DoesNotContain(
            outcome.Transcript,
            item => item is ToolResult { Text: "file contents" });
        Assert.DoesNotContain(
            outcome.Transcript,
            item => item is ToolResult { Text: "wrote" });
        Assert.Contains(
            outcome.Transcript,
            item => item is ChatMessage message
                && message.Text.Contains("Read then write App.cs.", StringComparison.Ordinal)
                && message.Text.StartsWith(CompactionPrompt.Marker, StringComparison.Ordinal));
        Assert.Contains(
            outcome.Transcript,
            item => item is ChatMessage { Role.Value: "user", Text: "third" });
        Assert.NotNull(client.LastRequest);
        var prompt = string.Join('\n', client.LastRequest.Items.OfType<ChatMessage>().Select(message => message.Text));
        Assert.Contains("[User]: first", prompt, StringComparison.Ordinal);
        Assert.Contains("## Objective", prompt, StringComparison.Ordinal);
        Assert.Contains(client.LastRequest.Items.OfType<ChatMessage>(), message =>
            message.Text.Contains("context preservation agent", StringComparison.Ordinal)
            && message.Text.Contains("Crystal Code", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompactAsync_FoldsPreviousSummaryIntoTheNextPrompt()
    {
        var client = new FixedChatClient(StructuredSummary("Continue the edit."));
        var compactor = new ContextCompactor(client);
        var transcript = new List<ChatItem>
        {
            new ChatMessage(ChatRole.System, "work"),
            new ChatMessage(ChatRole.System, CompactionPrompt.Marker + "\nOld summary body."),
            new ChatMessage(ChatRole.User, "first"),
            new ChatMessage(ChatRole.Assistant, "ok"),
            new ChatMessage(ChatRole.User, "second"),
            new ChatMessage(ChatRole.Assistant, "done")
        };

        var outcome = await compactor.CompactAsync(
            transcript,
            "No todos.",
            new CompactionLimits(100_000, tailBudget: 1));

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.NotNull(client.LastRequest);
        var prompt = string.Join('\n', client.LastRequest.Items.OfType<ChatMessage>().Select(message => message.Text));
        Assert.Contains("<prior-summary>", prompt, StringComparison.Ordinal);
        Assert.Contains("Old summary body.", prompt, StringComparison.Ordinal);
        Assert.Equal(
            1,
            outcome.Transcript.Count(item => item is ChatMessage message && CompactionSelection.IsSummary(message)));
    }

    [Fact]
    public async Task CompactAsync_IsUnchangedWhenEverythingFitsInTheTail()
    {
        var client = new FixedChatClient("should not run");
        var compactor = new ContextCompactor(client);
        var transcript = LongTranscript();

        var outcome = await compactor.CompactAsync(
            transcript,
            "No todos.",
            new CompactionLimits(100_000, tailBudget: 10_000));

        Assert.Equal(CompactionKind.Unchanged, outcome.Kind);
        Assert.Null(client.LastRequest);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task CompactAsync_ForceSummarizesWhenTheTailAlreadyHoldsEveryTurn()
    {
        var client = new FixedChatClient(StructuredSummary("Continue."));
        var compactor = new ContextCompactor(client);

        var outcome = await compactor.CompactAsync(
            LongTranscript(),
            "No todos.",
            new CompactionLimits(100_000, tailBudget: 10_000),
            scope: CompactionScope.LatestTurn);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.NotNull(client.LastRequest);
        Assert.NotNull(outcome.Summary);
        Assert.Contains("Continue.", outcome.Summary, StringComparison.Ordinal);
        Assert.StartsWith(CompactionPrompt.Marker, outcome.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(
            outcome.Transcript,
            item => item is ChatMessage { Role.Value: "user", Text: "first" });
        Assert.Contains(
            outcome.Transcript,
            item => item is ChatMessage { Role.Value: "user", Text: "third" });
    }

    [Fact]
    public async Task CompactAsync_ForceLeavesASingleTurnUnchanged()
    {
        var client = new FixedChatClient("should not run");
        var compactor = new ContextCompactor(client);
        var transcript = new List<ChatItem>
        {
            new ChatMessage(ChatRole.System, "work"),
            new ChatMessage(ChatRole.User, "only"),
            new ChatMessage(ChatRole.Assistant, "ok")
        };

        var outcome = await compactor.CompactAsync(
            transcript,
            "No todos.",
            new CompactionLimits(100_000, tailBudget: 10_000),
            scope: CompactionScope.LatestTurn);

        Assert.Equal(CompactionKind.Unchanged, outcome.Kind);
        Assert.Null(client.LastRequest);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task CompactAsync_FullFoldsTheLatestTurnAndKeepsOnlySystemAndSummary()
    {
        var client = new FixedChatClient(StructuredSummary("Continue."));
        var compactor = new ContextCompactor(client);
        var transcript = new List<ChatItem>
        {
            new ChatMessage(ChatRole.System, "work"),
            new ChatMessage(ChatRole.User, "only"),
            new ChatMessage(ChatRole.Assistant, "ok")
        };

        var outcome = await compactor.CompactAsync(
            transcript,
            "No todos.",
            new CompactionLimits(100_000, tailBudget: 10_000),
            scope: CompactionScope.Everything);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.NotNull(client.LastRequest);
        Assert.Equal(2, outcome.Transcript.Count);
        Assert.True(CompactionSelection.IsSummary(outcome.Transcript[1]));
    }

    [Fact]
    public async Task CompactAsync_IsExhaustedWhenSummaryFailsAndNothingCanBePruned()
    {
        var compactor = new ContextCompactor(new EmptyChatClient());
        var transcript = LongTranscript();

        var outcome = await compactor.CompactAsync(transcript, "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Equal(3, outcome.Transcript.OfType<ChatMessage>().Count(IsUser));
    }

    [Fact]
    public async Task CompactAsync_RejectsNumericOnlySummary()
    {
        var compactor = new ContextCompactor(new FixedChatClient(new string('7', 128)));

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
        Assert.Contains(outcome.Transcript, item => item is ChatMessage { Role.Value: "user", Text: "first" });
    }

    [Fact]
    public async Task CompactAsync_RejectsMissingDefaultSummarySections()
    {
        var compactor = new ContextCompactor(new FixedChatClient("## Objective\nA coherent sentence."));

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task CompactAsync_DoesNotRequireBuiltInHeadingsForCustomPrompt()
    {
        var compactor = new ContextCompactor(
            new FixedChatClient("Earlier work established the required API behavior."),
            userText: (_, _, _) => "Summarize the older conversation in one sentence.",
            requireDefaultStructure: () => false);

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.Contains("required API behavior", outcome.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompactAsync_DoesNotInferStructureRequirementFromRenderedPromptContent()
    {
        var compactor = new ContextCompactor(
            new FixedChatClient("Earlier work established the required API behavior."),
            userText: (_, _, _) => CompactionPrompt.OutputTemplateText,
            requireDefaultStructure: () => false);

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.Contains("required API behavior", outcome.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompactAsync_ReportsTheReturnedSummaryBeforeRebuilding()
    {
        var summary = StructuredSummary("Read then write App.cs.");
        string? seen = null;
        var compactor = new ContextCompactor(
            new FixedChatClient(summary),
            reportResponse: (response, _) =>
            {
                seen = Assert.IsType<ChatMessage>(response.Candidates[0].Items[0]).Text;
                return Task.CompletedTask;
            });

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(summary, seen);
        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.Contains(
            outcome.Transcript,
            item => item is ChatMessage message
                && message.Text.Contains(summary, StringComparison.Ordinal)
                && message.Text.StartsWith(CompactionPrompt.Marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompactAsync_ReportsABlankSummaryTheHostDiscards()
    {
        var reported = 0;
        var compactor = new ContextCompactor(
            new EmptyChatClient(),
            reportResponse: (_, _) =>
            {
                reported++;
                return Task.CompletedTask;
            });

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(1, reported);
        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
    }

    [Fact]
    public async Task CompactAsync_RetriesRetryableSummaryFailure()
    {
        var client = new FlakyChatClient(
            new DeepSeekException("slow down", statusCode: 429),
            StructuredSummary("Read then write App.cs."));
        var retries = new List<SessionRetryAttempt>();
        var compactor = new ContextCompactor(
            client,
            new SessionRetryOptions(5, (_, _) => Task.CompletedTask, () => 0),
            retries.Add);

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.Equal(2, client.Calls);
        Assert.Single(retries);
        Assert.Contains(
            outcome.Transcript,
            item => item is ChatMessage message
                && message.Text.Contains("Read then write App.cs.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompactAsync_IsExhaustedWhenTheSummarizerThrows()
    {
        var compactor = new ContextCompactor(
            new FlakyChatClient(new InvalidOperationException("provider down"), "unused"));

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task CompactAsync_PropagatesSummaryClientCreationFailure()
    {
        var compactor = new ContextCompactor(
            () => throw new InvalidOperationException("missing credential"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            compactor.CompactAsync(LongTranscript(), "No todos.", new CompactionLimits(1_000_000, tailBudget: 8)));

        Assert.Equal("missing credential", error.Message);
    }

    [Fact]
    public async Task CompactAsync_PropagatesReportingFailure()
    {
        var compactor = new ContextCompactor(
            new FixedChatClient(StructuredSummary("Read then write App.cs.")),
            reportResponse: (_, _) => throw new InvalidOperationException("usage ledger failed"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits));

        Assert.Equal("usage ledger failed", error.Message);
    }

    [Fact]
    public async Task CompactAsync_WhenDefaultPromptExceedsSummaryBudget_DoesNotCallModel()
    {
        var client = new FixedChatClient(StructuredSummary("Earlier work."));
        var compactor = new ContextCompactor(client);
        var limits = new CompactionLimits(4_096, tailBudget: 0);

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", limits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
        Assert.Null(client.LastRequest);
    }

    [Fact]
    public async Task CompactAsync_WhenPromptExceedsBudgetAfterPruning_DoesNotReportSummaryApplied()
    {
        var client = new FixedChatClient(StructuredSummary("Must not be used."));
        var compactor = new ContextCompactor(client);
        var transcript = new List<ChatItem>
        {
            new ChatMessage(ChatRole.System, "work"),
            new ChatMessage(ChatRole.User, "first"),
            JsonToolCall("1", "read", "{}"),
            new ToolResult("1", new string('x', 200_000)),
            new ChatMessage(ChatRole.Assistant, "read complete"),
            new ChatMessage(ChatRole.User, new string('y', 50_000)),
            new ChatMessage(ChatRole.Assistant, "continue"),
            new ChatMessage(ChatRole.User, "third"),
            new ChatMessage(ChatRole.Assistant, "finished")
        };

        var outcome = await compactor.CompactAsync(
            transcript,
            "No todos.",
            new CompactionLimits(4_096, tailBudget: 0),
            scope: CompactionScope.Everything);

        Assert.Equal(CompactionKind.Pruned, outcome.Kind);
        Assert.Null(outcome.Summary);
        Assert.Null(client.LastRequest);
        Assert.Contains(outcome.Transcript, item => item is ToolResult { Text: ContextCompactor.OmittedResultText });
    }

    [Fact]
    public void SummaryPromptBudget_ScalesWithTheWindow()
    {
        var wide = new CompactionLimits(200_000);
        var configured = new CompactionLimits(200_000, summaryOutputTokens: 40_000);
        var cappedWriter = new CompactionLimits(200_000, maxTokens: 24_000, summaryOutputTokens: 32_000);
        var small = new CompactionLimits(8_000);

        Assert.Equal(CompactionLimits.DefaultSummaryOutputTokens, wide.SummaryOutputCap());
        Assert.Equal(175_424, wide.SummaryPromptBudget());
        Assert.Equal(40_000, configured.SummaryOutputCap());
        Assert.Equal(160_000, configured.SummaryPromptBudget());
        Assert.Equal(24_000, cappedWriter.SummaryOutputCap());
        Assert.Equal(176_000, cappedWriter.SummaryPromptBudget());
        var oneMillionOutputCap = new CompactionLimits(272_000, maxTokens: 1_000_000);
        Assert.Equal(24_576, oneMillionOutputCap.SummaryOutputCap());
        Assert.Equal(247_424, oneMillionOutputCap.SummaryPromptBudget());
        // A small window caps the summary below half the window so the result
        // still fits under the compact limit.
        Assert.Equal(1_500, small.SummaryOutputCap());
        Assert.Equal(6_500, small.SummaryPromptBudget());
    }

    [Fact]
    public void ResolveTailBudget_CapsTheVerbatimTail()
    {
        var limits = new CompactionLimits(200_000);

        Assert.Equal(CompactionLimits.MaxPreserveRecentTokens, limits.ResolveTailBudget());
    }

    [Fact]
    public async Task CompactAsync_TreatsLengthAsNoSummary()
    {
        var compactor = new ContextCompactor(new LengthChatClient("## Objective\n- cut off"));

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
        Assert.DoesNotContain(outcome.Transcript, item => item is ChatMessage message && message.Text.Contains("cut off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompactAsync_TreatsEmptyCandidatesAsNoSummary()
    {
        var compactor = new ContextCompactor(new EmptyCandidatesChatClient());

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", TightLimits);

        Assert.Equal(CompactionKind.Exhausted, outcome.Kind);
        Assert.Null(outcome.Summary);
    }

    [Fact]
    public async Task CompactAsync_ForwardsReasoningAndUsesTheSmallerSummaryWindow()
    {
        var client = new FixedChatClient(StructuredSummary("Kept."));
        var reasoning = new ReasoningOptions(ReasoningMode.Enabled, new ReasoningEffort("high"));
        var compactor = new ContextCompactor(client, reasoning: reasoning);
        var narrow = new CompactionLimits(100_000, tailBudget: 4_000, summaryWindow: 8_000);
        var limits = new CompactionLimits(100_000, tailBudget: 8, summaryWindow: 50_000);

        Assert.Equal(4_000, narrow.ResolveTailBudget());
        Assert.Equal(1_500, narrow.SummaryOutputCap());
        Assert.Equal(6_500, narrow.SummaryPromptBudget());
        Assert.Equal(9_375, limits.SummaryOutputCap());
        Assert.Equal(40_625, limits.SummaryPromptBudget());
        var summarizer = new CompactionLimits(
            200_000,
            maxTokens: 128_000,
            summaryWindow: 32_000,
            summaryMaxTokens: 4_096,
            useSummaryMaxTokens: true);
        var wideWriter = new CompactionLimits(
            200_000,
            maxTokens: 1_024,
            summaryWindow: 200_000,
            summaryMaxTokens: 128_000,
            useSummaryMaxTokens: true,
            summaryOutputTokens: 128_000);
        Assert.Equal(4_096, summarizer.SummaryOutputCap());
        Assert.Equal(40_000, wideWriter.SummaryOutputCap());

        var outcome = await compactor.CompactAsync(LongTranscript(), "No todos.", limits);

        Assert.Equal(CompactionKind.Applied, outcome.Kind);
        Assert.Equal(ReasoningMode.Enabled, client.LastRequest!.Reasoning!.Mode);
        Assert.Equal("high", client.LastRequest.Reasoning.Effort!.Value);
    }

    private static CompactionLimits TightLimits { get; } = new(100_000, tailBudget: 8);

    private static string StructuredSummary(string objective) =>
        string.Join('\n',
        [
            "## Objective",
            $"- {objective}",
            "",
            "## User Requirements & Constraints",
            "- Preserve the requested constraints.",
            "",
            "## Technical Context",
            "- (none)",
            "",
            "## Decisions & Rationale",
            "- (none)",
            "",
            "## Work State",
            "### Completed",
            "- Reviewed earlier work.",
            "",
            "### Active",
            "- Continue the task.",
            "",
            "### Blocked",
            "- (none)",
            "",
            "## Implementation Details",
            "- (none)",
            "",
            "## Verification & Evidence",
            "- (none)",
            "",
            "## Known Issues & Risks",
            "- (none)",
            "",
            "## Next Move",
            "1. Continue the task.",
            "2. (none)",
            "3. (none)",
            "",
            "## Relevant Files",
            "- (none)"
        ]);

    private static List<ChatItem> LongTranscript() =>
    [
        new ChatMessage(ChatRole.System, "work"),
        new ChatMessage(ChatRole.User, "first"),
        new ChatMessage(ChatRole.Assistant, "ok"),
        JsonToolCall("1", "read", """{"path":"a.txt"}"""),
        new ToolResult("1", "file contents"),
        new ChatMessage(ChatRole.User, "second"),
        JsonToolCall("2", "write", """{"path":"App.cs","contents":"x"}"""),
        new ToolResult("2", "wrote"),
        new ChatMessage(ChatRole.User, "third"),
        new ChatMessage(ChatRole.Assistant, "done")
    ];

    private static bool IsUser(ChatMessage message) => message.Role.Value == "user";

    private sealed class EmptyCandidatesChatClient : IChatClient
    {
        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse([]));
    }

    private sealed class LengthChatClient : IChatClient
    {
        private readonly string _text;

        public LengthChatClient(string text)
        {
            _text = text;
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new ChatResponse(
                [
                    new ChatCandidate(
                        [new ChatMessage(ChatRole.Assistant, _text)],
                        FinishReason.Length)
                ]));
    }

    private sealed class EmptyChatClient : IChatClient
    {
        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new ChatResponse(
                [
                    new ChatCandidate(
                        [new ChatMessage(ChatRole.Assistant, " ")],
                        FinishReason.Stop)
                ]));
    }

    private sealed class FlakyChatClient : IChatClient
    {
        private readonly Exception _failure;
        private readonly string _text;

        public FlakyChatClient(Exception failure, string text)
        {
            _failure = failure;
            _text = text;
        }

        public int Calls { get; private set; }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            if (Calls == 1)
            {
                throw _failure;
            }

            return Task.FromResult(
                new ChatResponse(
                [
                    new ChatCandidate(
                        [new ChatMessage(ChatRole.Assistant, _text)],
                        FinishReason.Stop)
                ]));
        }
    }
}
