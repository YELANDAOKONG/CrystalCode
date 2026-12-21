using System.Collections.Immutable;

using Crystal;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Sessions;
using CrystalCode.Plugins.Clients;
using CrystalCode.Storage.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class StatusTextTests
{
    [Fact]
    public void RequestUsageRows_ShowCoverageForKnownAndMissingFieldsSeparately()
    {
        var ledger = new ProviderUsageLedger("session");
        var request = new ActivitySample("request", DateTimeOffset.UtcNow) { Scope = "Main", Provider = "relay", Model = "model" };
        ledger.Record(request, new ProviderRequestUsage(2, InputTokens: 100, CacheReadTokens: 0)
        {
            CacheWritesByLifetime = ImmutableDictionary<int, long>.Empty.Add(300, 5)
        });
        ledger.Record(request, new ProviderRequestUsage(1, InputTokens: 50));
        ledger.Record(request, new ProviderRequestUsage(1));

        var usage = Assert.Single(ledger.Snapshot());
        Assert.Equal(3, usage.RequestCount);
        Assert.Equal(4, usage.HttpAttempts);
        Assert.Equal(2, usage.UsageReports);
        Assert.Equal(2, usage.Coverage.InputTokens);
        Assert.Equal(1, usage.Coverage.CacheReadTokens);
        Assert.Equal(0, usage.Coverage.CacheWriteTokens);
        var rows = StatusText.RequestUsageRows(usage).ToDictionary(row => row.Label, row => row.Value);
        Assert.Equal("150 (2/3 requests)", rows["Input"]);
        Assert.Equal("0 (1/3 requests)", rows["Cache reads"]);
        Assert.Equal("--", rows["Cache writes"]);
        Assert.Equal("5 (1/3 requests)", rows["  300 s lifetime"]);
    }

    [Fact]
    public void Format_IncludesDetailedSessionModelActivityAndCapabilities()
    {
        var status = new SessionStatus(
            SessionId: "session-1",
            StartedUtc: new DateTimeOffset(2026, 9, 2, 3, 4, 5, TimeSpan.Zero),
            WorkspaceRoot: "/work/crystal",
            PlanMode: false,
            Approval: ApprovalMode.Review,
            Thinking: "Think Medium",
            PromptSet: "focused",
            Provider: "openai",
            Model: "gpt-5",
            ContextWindow: 1_000,
            Usage: new TokenUsage(100, 20),
            UserTurns: 3,
            ModelCalls: 4,
            ToolCalls: 5,
            QueuedMessages: 1,
            Todos: 2,
            SkillsEnabled: true,
            ExternalToolsEnabled: true,
            EstimatedTokensEnabled: false,
            VerboseToolsEnabled: true,
            VerboseCommandsEnabled: false,
            VerboseResultsEnabled: false,
            VerboseCallsEnabled: false,
            VerboseApprovalsEnabled: false,
            VerboseThinkingEnabled: false,
            VerboseReviewEnabled: false,
            PlanTools: 7,
            WorkTools: 8,
            ExternalTools: 2,
            CumulativeUsage: new TokenUsage(1_000, 200));

        var text = StatusText.Format(status, full: true);

        Assert.Contains("Session ID       session-1", text, StringComparison.Ordinal);
        Assert.Contains("Started          2026-09-02 03:04:05 UTC", text, StringComparison.Ordinal);
        Assert.Contains("Mode        Work", text, StringComparison.Ordinal);
        Assert.Contains("Approval    Review", text, StringComparison.Ordinal);
        Assert.Contains("Thinking  Medium", text, StringComparison.Ordinal);
        Assert.Contains("Prompt set  focused", text, StringComparison.Ordinal);
        Assert.Contains("Provider  openai", text, StringComparison.Ordinal);
        Assert.Contains("Usage   120 / 1,000 (12%)", text, StringComparison.Ordinal);
        Assert.Contains("Session total   1,200", text, StringComparison.Ordinal);
        Assert.Contains("Latest request", text, StringComparison.Ordinal);
        Assert.Contains("Model calls      4", text, StringComparison.Ordinal);
        Assert.Contains("External loaded  2", text, StringComparison.Ordinal);
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Verbose approvals", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("Off", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Verbose results", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("Off", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Verbose calls", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("Off", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Verbose review", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("Off", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Verbose thinking", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("Off", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Global rules", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("On", StringComparison.Ordinal));
        Assert.Contains(
            text.Split('\n'),
            line => line.Contains("Project rules", StringComparison.Ordinal)
                && line.TrimEnd().EndsWith("On", StringComparison.Ordinal));
        Assert.DoesNotContain("Approval model", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Approval thinking", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_IncludesTheApprovalModelOnlyWhenSet()
    {
        var status = new SessionStatus(
            SessionId: "session-1",
            StartedUtc: DateTimeOffset.UnixEpoch,
            WorkspaceRoot: "/work",
            PlanMode: false,
            Approval: ApprovalMode.Review,
            Thinking: "Think Medium",
            PromptSet: "default",
            Provider: "openai",
            Model: "gpt-5",
            ContextWindow: 1_000,
            Usage: null,
            UserTurns: 0,
            ModelCalls: 0,
            ToolCalls: 0,
            QueuedMessages: 0,
            Todos: 0,
            SkillsEnabled: true,
            ExternalToolsEnabled: true,
            EstimatedTokensEnabled: false,
            VerboseToolsEnabled: true,
            VerboseCommandsEnabled: true,
            PlanTools: 1,
            WorkTools: 1,
            ExternalTools: 0,
            CumulativeUsage: null,
            ApprovalModel: "openai / gpt-6-sol",
            ApprovalThinking: "Think High");

        var text = StatusText.Format(status, full: false);

        Assert.Contains("Approval model", text, StringComparison.Ordinal);
        Assert.Contains("openai / gpt-6-sol", text, StringComparison.Ordinal);
        Assert.Contains("Approval thinking  High", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_ShowsMissingUsageAndUnavailableThinking()
    {
        var status = new SessionStatus(
            "session-2",
            DateTimeOffset.UnixEpoch,
            "/work",
            true,
            ApprovalMode.Default,
            string.Empty,
            "default",
            "deepseek",
            "deepseek-chat",
            128_000,
            null,
            0,
            0,
            0,
            0,
            0,
            false,
            false,
            false,
            true,
            true,
            4,
            6,
            0,
            null);

        var text = StatusText.Format(status, full: false);

        Assert.Contains("Thinking  Unavailable", text, StringComparison.Ordinal);
        Assert.Contains("Usage   -- / 128,000", text, StringComparison.Ordinal);
        Assert.Contains("Session input   --", text, StringComparison.Ordinal);
        Assert.Contains("External tools", text, StringComparison.Ordinal);
        Assert.Contains("Custom status line", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Activity", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Session ID", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_ShowsRetryPoliciesOnlyInFull()
    {
        var status = new SessionStatus(
            "session-3",
            DateTimeOffset.UnixEpoch,
            "/work",
            false,
            ApprovalMode.Review,
            "Think Medium",
            "default",
            "openai",
            "gpt-5",
            1_000,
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
            1,
            1,
            0,
            null,
            Retry: "5 retries, 2s base x2, 25% jitter, 30s cap",
            ApprovalRetry: "Disabled");

        var full = StatusText.Format(status, full: true);
        var brief = StatusText.Format(status, full: false);

        Assert.Contains("30s cap", full, StringComparison.Ordinal);
        Assert.Contains("Approval retry", full, StringComparison.Ordinal);
        Assert.DoesNotContain("30s cap", brief, StringComparison.Ordinal);
        Assert.DoesNotContain("Approval retry", brief, StringComparison.Ordinal);
    }
}
