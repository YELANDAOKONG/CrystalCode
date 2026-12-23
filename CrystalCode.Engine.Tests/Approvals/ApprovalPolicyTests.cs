using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Approvals.Interfaces;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Skills;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Web;

using Xunit;

namespace CrystalCode.Engine.Tests.Approvals;

public sealed class ApprovalPolicyTests
{
    [Fact]
    public async Task DecideAsync_Default_AutoExecutesRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, """{"path":"a.txt"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Risk.Read, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("edit")]
    [InlineData("review")]
    [InlineData("audit")]
    public async Task DecideAsync_WebSearch_PassesWithoutAPromptInEveryMode(string mode)
    {
        using var context = new ApprovalContext(new ApprovalMode(mode));
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var search = await policy.DecideAsync(
            JsonToolCall("1", WebSearchTool.ToolName, """{"query":"crystal"}"""));
        var fetch = await policy.DecideAsync(
            JsonToolCall("2", WebFetchTool.ToolName, """{"url":"https://example.com"}"""));

        Assert.Equal(ToolInvocationAction.Execute, search.Action);
        Assert.Equal(ToolInvocationAction.Execute, fetch.Action);
        Assert.Equal(0, prompt.Count);
    }

    [Fact]
    public async Task DecideAsync_OtherNetworkTool_StillAsks()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            advise: static (call, classification) => call.Name == ReadTool.ToolName
                ? new ToolClassification(Risk.Read, Authority.Network, "network")
                : classification);

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, """{"path":"a.txt"}"""));

        Assert.NotEqual(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Fact]
    public async Task DecideAsync_RequirePrompt_AsksBeforeARead()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(
            prompt,
            advise: static (_, classification) => classification with { RequirePrompt = true });

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, """{"path":"a.txt"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(0, prompt.PassCount);
    }

    [Fact]
    public async Task DecideAsync_Default_AsksForOutsideRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        using var outside = new TemporaryWorkspace();
        var file = Path.Combine(outside.Path, "note.txt");
        File.WriteAllText(file, "hello");
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(prompt);
        var json = "{\"path\":\"" + file.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(0, prompt.PassCount);
        Assert.Equal(Risk.Read, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Review_AllowsOutsideReadWhenReviewerAllows()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        using var outside = new TemporaryWorkspace();
        var file = Path.Combine(outside.Path, "note.txt");
        File.WriteAllText(file, "hello");
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(
            ApprovalReviewVerdict.Allow("outside read matches the task"));
        var policy = context.CreatePolicy(prompt, reviewer);
        var json = "{\"path\":\"" + file.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Review, prompt.LastPassReason);
        Assert.NotNull(reviewer.LastRequest);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Full_AutoExecutesOutsideRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Full);
        using var outside = new TemporaryWorkspace();
        var file = Path.Combine(outside.Path, "note.txt");
        File.WriteAllText(file, "hello");
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(prompt);
        var json = "{\"path\":\"" + file.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Plan_AsksForOutsideRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Plan);
        using var outside = new TemporaryWorkspace();
        var file = Path.Combine(outside.Path, "note.txt");
        File.WriteAllText(file, "hello");
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(prompt);
        var json = "{\"path\":\"" + file.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Default_AutoExecutesSkillsDirectoryRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        using var outside = new TemporaryWorkspace();
        var skillsRoot = Path.Combine(outside.Path, "skills");
        Directory.CreateDirectory(skillsRoot);
        var loose = Path.Combine(skillsRoot, "notes.md");
        File.WriteAllText(loose, "extra");
        var catalog = new SkillCatalog([], [skillsRoot]);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt, skills: catalog);
        var json = "{\"path\":\"" + loose.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Review_AutoExecutesSkillsDirectoryRead()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        using var outside = new TemporaryWorkspace();
        var skillsRoot = Path.Combine(outside.Path, "skills");
        Directory.CreateDirectory(skillsRoot);
        var nested = Path.Combine(skillsRoot, "demo-skill", "scripts", "setup.sh");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, "echo");
        var catalog = new SkillCatalog([], [skillsRoot]);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Deny("should not run")),
            skills: catalog);
        var json = "{\"path\":\"" + nested.Replace("\\", "/") + "\"}";

        var decision = await policy.DecideAsync(
            JsonToolCall("1", ReadTool.ToolName, json));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Default_AsksForWorkspaceWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Fact]
    public async Task DecideAsync_Edit_AutoExecutesWorkspaceWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Edit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_AutomaticExternalTool_SkipsPromptAndReview()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(ApprovalReviewVerdict.Deny("should not run"));
        var classifier = new FixedApprovalClassifier(
            "websearch",
            new ToolClassification(Risk.Write, Authority.Workspace, "External tool"));
        var policy = context.CreatePolicy(
            prompt,
            reviewer,
            classifiers: [classifier],
            automaticTools: new HashSet<string>(StringComparer.Ordinal) { "websearch" });

        var decision = await policy.DecideAsync(
            JsonToolCall("1", "websearch", """{"query":"Crystal"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(0, prompt.ReviewCount);
        Assert.Equal(1, prompt.PassCount);
        Assert.Null(reviewer.LastRequest);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("review")]
    [InlineData("audit")]
    public async Task DecideAsync_DeclaredReadOnlyNetworkTool_SkipsPromptAndReview(string mode)
    {
        using var context = new ApprovalContext(ApprovalMode.Parse(mode));
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(ApprovalReviewVerdict.Deny("should not run"));
        var classifier = new FixedApprovalClassifier(
            "websearch",
            new ToolClassification(Risk.Read, Authority.Network, "Web search"));
        var policy = context.CreatePolicy(
            prompt,
            reviewer,
            classifiers: [classifier],
            readOnlyNetworkTools: new HashSet<string>(StringComparer.Ordinal) { "websearch" });

        var decision = await policy.DecideAsync(
            JsonToolCall("1", "websearch", """{"query":"Crystal"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(0, prompt.ReviewCount);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(Authority.Network, prompt.LastClassification?.Authority);
        Assert.Null(reviewer.LastRequest);
    }

    [Fact]
    public async Task DecideAsync_UndeclaredReadOnlyNetworkTool_StillAsks()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var classifier = new FixedApprovalClassifier(
            "lookup",
            new ToolClassification(Risk.Read, Authority.Network, "Lookup"));
        var policy = context.CreatePolicy(prompt, classifiers: [classifier]);

        var decision = await policy.DecideAsync(
            JsonToolCall("1", "lookup", """{"query":"Crystal"}"""));

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Theory]
    [InlineData("write", "network", false)]
    [InlineData("read", "outsideworkspace", false)]
    [InlineData("privileged", "network", false)]
    [InlineData("read", "network", true)]
    public async Task DecideAsync_DeclaredNetworkTool_OnlyPassesPlainReadNetwork(
        string risk,
        string authority,
        bool requirePrompt)
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var classifier = new FixedApprovalClassifier(
            "lookup",
            new ToolClassification(new Risk(risk), new Authority(authority), "Lookup", requirePrompt));
        var policy = context.CreatePolicy(
            prompt,
            classifiers: [classifier],
            readOnlyNetworkTools: new HashSet<string>(StringComparer.Ordinal) { "lookup" });

        var decision = await policy.DecideAsync(
            JsonToolCall("1", "lookup", """{"query":"Crystal"}"""));

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Fact]
    public async Task DecideAsync_Full_AutoExecutesWorkspaceBash()
    {
        using var context = new ApprovalContext(ApprovalMode.Full);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"dotnet test"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Review_AutoExecutesWorkspaceWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(
            ApprovalReviewVerdict.Deny("should not run"));
        var policy = context.CreatePolicy(prompt, reviewer);

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(0, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
        Assert.Null(reviewer.LastRequest);
    }

    [Fact]
    public async Task DecideAsync_Review_SendsOutsideWriteToTheReviewer()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("the user asked for this file")));

        var decision = await policy.DecideAsync(OutsideWriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Review, prompt.LastPassReason);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Audit_SendsOutsideWriteToTheReviewer()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("the user asked for this file")));

        var decision = await policy.DecideAsync(OutsideWriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Review, prompt.LastPassReason);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Edit_AsksForOutsideWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Edit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(OutsideWriteCall());

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(0, prompt.ReviewCount);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Full_AutoExecutesOutsideWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Full);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(OutsideWriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(Authority.OutsideWorkspace, prompt.LastClassification?.Authority);
    }

    [Fact]
    public async Task DecideAsync_Review_AllowsBashWhenReviewerAllows()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("matches the request")));

        var decision = await policy.DecideAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"dotnet test"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Review, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.NotNull(prompt.LastReview);
        Assert.Equal("matches the request", prompt.LastReview.Rationale);
    }

    [Fact]
    public async Task DecideAsync_Audit_AllowsWriteWhenReviewerAllows()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("matches the request")));

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(ApprovalPassReason.Review, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.NotNull(prompt.LastReview);
        Assert.Equal(ReviewRiskLevel.Low, prompt.LastReview.RiskLevel);
        Assert.Equal(ReviewAuthorization.High, prompt.LastReview.UserAuthorization);
        Assert.Equal("matches the request", prompt.LastReview.Rationale);
    }

    [Fact]
    public async Task DecideAsync_Audit_RejectsWhenReviewerDenies()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var policy = context.CreatePolicy(
            new ThrowingApprovalPrompt(),
            new FixedApprovalReviewer(
                ApprovalReviewVerdict.Deny("not part of the requested work")));

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(
            "The approval reviewer declined this action: not part of the requested work"
            + ApprovalPolicy.RetryGuidance,
            decision.RejectionOutput?.Text);
    }

    [Fact]
    public async Task DecideAsync_Audit_AsksUserWhenReviewerIsUncertain()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.AskUser("unclear")));

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.NotNull(prompt.LastReview);
    }

    [Fact]
    public async Task DecideAsync_Audit_AsksUserWhenConversationMissing()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("should not run")),
            userRequest: "");

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Fact]
    public async Task DecideAsync_Audit_AttachesEarlierUserTurns()
    {
        using var context = new ApprovalContext(ApprovalMode.Audit);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("matches the task"));
        var policy = context.CreatePolicy(
            prompt,
            reviewer,
            conversation:
            [
                new ChatMessage(ChatRole.System, "You are Crystal Code."),
                new ChatMessage(ChatRole.User, "Run the tests and fix failures."),
                new ChatMessage(ChatRole.Assistant, "Working."),
                new ChatMessage(ChatRole.User, "how's it going?")
            ]);

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.NotNull(reviewer.LastRequest);
        Assert.Contains(
            "Run the tests and fix failures.",
            reviewer.LastRequest.Conversation,
            StringComparison.Ordinal);
        Assert.Contains(
            "how's it going?",
            reviewer.LastRequest.Conversation,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "You are Crystal Code.",
            reviewer.LastRequest.Conversation,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecideAsync_Review_ForbiddenAllowStillAsksUser()
    {
        using var context = new ApprovalContext(ApprovalMode.Review);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(
            prompt,
            new FixedApprovalReviewer(ApprovalReviewVerdict.Allow("looks fine")));

        var decision = await policy.DecideAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"sudo ls"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(Risk.Forbidden, prompt.LastClassification?.Risk);
    }

    [Fact]
    public async Task DecideAsync_Full_AutoExecutesForbiddenBash()
    {
        using var context = new ApprovalContext(ApprovalMode.Full);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowOnce);
        var policy = context.CreatePolicy(prompt);

        var decision = await policy.DecideAsync(
            JsonToolCall("1", BashTool.ToolName, """{"command":"sudo ls"}"""));

        Assert.Equal(ToolInvocationAction.Execute, decision.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(Risk.Forbidden, prompt.LastClassification?.Risk);
    }

    [Fact]
    public async Task DecideAsync_Plan_RejectsWrite()
    {
        using var context = new ApprovalContext(ApprovalMode.Plan);
        var policy = context.CreatePolicy(new ThrowingApprovalPrompt());

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal("Plan mode does not allow write.", decision.RejectionOutput?.Text);
    }

    [Theory]
    [InlineData(BackgroundBashStartTool.ToolName, "{\"command\":\"sleep 1\"}")]
    [InlineData(BackgroundBashStopTool.ToolName, "{\"taskId\":\"task_1\"}")]
    public async Task DecideAsync_Plan_RejectsBackgroundBashSideEffects(
        string toolName,
        string arguments)
    {
        using var context = new ApprovalContext(ApprovalMode.Plan);
        var policy = context.CreatePolicy(new ThrowingApprovalPrompt());

        var decision = await policy.DecideAsync(JsonToolCall("1", toolName, arguments));

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal($"Plan mode does not allow {toolName}.", decision.RejectionOutput?.Text);
    }

    [Fact]
    public async Task DecideAsync_Default_RejectsWhenUserDenies()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var policy = context.CreatePolicy(new RecordingApprovalPrompt(ApprovalChoice.Deny));

        var decision = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(ApprovalPolicy.RejectedText, decision.RejectionOutput?.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public void DenyWithReason_BlankReasonReturnsPlainDenial(string? reason)
    {
        Assert.Same(ApprovalChoice.Deny, ApprovalChoice.DenyWithReason(reason));
    }

    [Fact]
    public async Task DecideAsync_DenialWithReason_IncludesItOnlyInTheRejection()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var choice = ApprovalChoice.DenyWithReason("  Keep App.cs unchanged.\r\nEdit the test instead.  ");
        var reports = new List<ApprovalDecisionReported>();
        var policy = context.CreatePolicy(new RecordingApprovalPrompt(choice), report: reports.Add);
        var call = WriteCall();

        var decision = await policy.DecideAsync(call);

        Assert.Equal(ToolInvocationAction.Reject, decision.Action);
        Assert.Equal(ToolResultStatus.Failure, decision.RejectionOutput?.Status);
        Assert.Equal(
            ApprovalPolicy.RejectedText + "\nReason from the user: Keep App.cs unchanged.\nEdit the test instead.",
            decision.RejectionOutput?.Text);
        Assert.Equal(
            new ApprovalDecisionReported(call.CallId, "operator", "deny", "operator_choice"),
            Assert.Single(reports));
    }

    [Fact]
    public async Task DecideAsync_SessionGrant_SkipsLaterPrompt()
    {
        using var context = new ApprovalContext(ApprovalMode.Default);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowSession);
        var policy = context.CreatePolicy(prompt);

        await policy.DecideAsync(WriteCall());
        var second = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Execute, second.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Grant, prompt.LastPassReason);
        Assert.Equal(Risk.Write, prompt.LastClassification?.Risk);
        Assert.Equal(Authority.Workspace, prompt.LastClassification?.Authority);
    }

    [Theory]
    [InlineData(false, "write", "outside_workspace", false)]
    [InlineData(true, "write", "outside_workspace", false)]
    [InlineData(false, "write", "network", false)]
    [InlineData(true, "write", "network", false)]
    [InlineData(false, "privileged", "workspace", false)]
    [InlineData(true, "privileged", "privileged_escalation", false)]
    [InlineData(false, "forbidden", "privileged_escalation", false)]
    [InlineData(true, "forbidden", "privileged_escalation", false)]
    [InlineData(false, "write", "workspace", true)]
    [InlineData(true, "write", "workspace", true)]
    public async Task DecideAsync_ExistingGrant_RechecksRaisedClassification(
        bool persistent, string risk, string authority, bool requirePrompt)
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        var workspace = new Workspace(root.Path);
        var grants = new GrantStore(home.Home);
        var firstCall = JsonToolCall("1", "patchsite", "{\"patch\":\"inside\"}");
        var first = new ApprovalPolicy(
            ApprovalMode.Default, workspace, grants,
            new RecordingApprovalPrompt(persistent ? ApprovalChoice.AllowPersistent : ApprovalChoice.AllowSession),
            classifiers: [new FixedApprovalClassifier("patchsite",
                new ToolClassification(Risk.Write, Authority.Workspace, "Workspace patch"))]);
        Assert.Equal(ToolInvocationAction.Execute, (await first.DecideAsync(firstCall)).Action);

        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var second = new ApprovalPolicy(
            ApprovalMode.Default, workspace, persistent ? new GrantStore(home.Home) : grants, prompt,
            classifiers: [new FixedApprovalClassifier("patchsite",
                new ToolClassification(new Risk(risk), new Authority(authority), "Raised patch", requirePrompt))]);
        var result = await second.DecideAsync(JsonToolCall("2", "patchsite", "{\"patch\":\"outside\"}"));

        Assert.Equal(ToolInvocationAction.Reject, result.Action);
        Assert.Equal(1, prompt.Count);
        Assert.Equal(0, prompt.PassCount);
    }

    [Theory]
    [InlineData("review", "allow")]
    [InlineData("audit", "allow")]
    [InlineData("review", "deny")]
    [InlineData("audit", "ask")]
    public async Task DecideAsync_RequirePrompt_ReviewerCannotReplaceOperator(string mode, string outcome)
    {
        using var context = new ApprovalContext(new ApprovalMode(mode));
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(new ApprovalReviewVerdict(
            outcome, ReviewRiskLevel.Low, ReviewAuthorization.High, "Review result"));
        var policy = context.CreatePolicy(prompt, reviewer,
            advise: static (_, classification) => classification with { RequirePrompt = true });

        var result = await policy.DecideAsync(WriteCall());

        Assert.Equal(ToolInvocationAction.Reject, result.Action);
        Assert.Equal(1, prompt.ReviewCount);
        Assert.Equal(outcome == "deny" ? 0 : 1, prompt.Count);
        Assert.Equal(0, prompt.PassCount);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("edit")]
    public async Task DecideAsync_RequirePrompt_OverridesAutomaticTool(string mode)
    {
        using var context = new ApprovalContext(new ApprovalMode(mode));
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = context.CreatePolicy(prompt,
            classifiers: [new FixedApprovalClassifier("patchsite",
                new ToolClassification(Risk.Write, Authority.Workspace, "Patch", RequirePrompt: true))],
            automaticTools: new HashSet<string> { "patchsite" });

        var result = await policy.DecideAsync(JsonToolCall("1", "patchsite", "{}"));

        Assert.Equal(ToolInvocationAction.Reject, result.Action);
        Assert.Equal(1, prompt.Count);
    }

    [Theory]
    [InlineData("write", "outside_workspace", false)]
    [InlineData("write", "network", false)]
    [InlineData("privileged", "workspace", false)]
    [InlineData("forbidden", "privileged_escalation", false)]
    [InlineData("write", "workspace", true)]
    public async Task DecideAsync_RestrictedCall_DoesNotRememberPersistentChoice(
        string risk, string authority, bool requirePrompt)
    {
        using var home = new TemporaryHome();
        using var root = new TemporaryWorkspace();
        var grants = new GrantStore(home.Home);
        var call = JsonToolCall("1", "patchsite", "{}");
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.AllowPersistent);
        var policy = new ApprovalPolicy(ApprovalMode.Default, new Workspace(root.Path), grants, prompt,
            classifiers: [new FixedApprovalClassifier("patchsite",
                new ToolClassification(new Risk(risk), new Authority(authority), "Patch", requirePrompt))]);

        Assert.Equal(ToolInvocationAction.Execute, (await policy.DecideAsync(call)).Action);
        Assert.Equal(ToolInvocationAction.Execute, (await policy.DecideAsync(call)).Action);
        Assert.Equal(2, prompt.Count);
        Assert.False(grants.Contains(root.Path, call));
        Assert.False(File.Exists(home.Home.PermissionsPath));
    }

    [Fact]
    public async Task DecideAsync_WorkspacePatch_PersistentGrantStillWorksAfterReload()
    {
        using var home = new TemporaryHome();
        using var root = new TemporaryWorkspace();
        var workspace = new Workspace(root.Path);
        var call = JsonToolCall("1", "patchsite", "{}");
        IApprovalClassifier[] classifiers = [new FixedApprovalClassifier("patchsite",
            new ToolClassification(Risk.Write, Authority.Workspace, "Patch"))];
        var first = new ApprovalPolicy(ApprovalMode.Default, workspace, new GrantStore(home.Home),
            new RecordingApprovalPrompt(ApprovalChoice.AllowPersistent), classifiers: classifiers);
        await first.DecideAsync(call);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var second = new ApprovalPolicy(ApprovalMode.Default, workspace, new GrantStore(home.Home), prompt,
            classifiers: classifiers);

        Assert.Equal(ToolInvocationAction.Execute, (await second.DecideAsync(call)).Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(ApprovalPassReason.Grant, prompt.LastPassReason);
    }

    [Theory]
    [InlineData("read", "workspace", false)]
    [InlineData("write", "outside_workspace", false)]
    [InlineData("write", "network", false)]
    [InlineData("privileged", "privileged_escalation", false)]
    [InlineData("forbidden", "privileged_escalation", false)]
    [InlineData("write", "workspace", true)]
    public async Task DecideAsync_Full_AutoExecutesRegardlessOfClassification(
        string risk, string authority, bool requirePrompt)
    {
        using var context = new ApprovalContext(ApprovalMode.Full);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var reviewer = new FixedApprovalReviewer(ApprovalReviewVerdict.Deny("should not run"));
        var policy = context.CreatePolicy(prompt, reviewer,
            classifiers: [new FixedApprovalClassifier("patchsite",
                new ToolClassification(new Risk(risk), new Authority(authority), "Patch", requirePrompt))]);

        var result = await policy.DecideAsync(JsonToolCall("1", "patchsite", "{}"));

        Assert.Equal(ToolInvocationAction.Execute, result.Action);
        Assert.Equal(0, prompt.Count);
        Assert.Equal(0, prompt.ReviewCount);
        Assert.Equal(1, prompt.PassCount);
        Assert.Equal(ApprovalPassReason.Policy, prompt.LastPassReason);
        Assert.Null(reviewer.LastRequest);
    }

    private static ToolCall WriteCall() =>
        JsonToolCall(
            "1",
            WriteTool.ToolName,
            """{"path":"src/App.cs","contents":"x"}""");

    private static ToolCall OutsideWriteCall() =>
        JsonToolCall(
            "1",
            WriteTool.ToolName,
            """{"path":"../escape.txt","contents":"x"}""");

    private sealed class FixedApprovalClassifier : IApprovalClassifier
    {
        private readonly string _name;
        private readonly ToolClassification _classification;

        public FixedApprovalClassifier(string name, ToolClassification classification)
        {
            _name = name;
            _classification = classification;
        }

        public bool TryClassify(
            ToolCall call,
            Workspace workspace,
            out ToolClassification classification)
        {
            classification = _classification;
            return call.Name == _name;
        }
    }

    internal sealed class ApprovalContext : IDisposable
    {
        private readonly TemporaryWorkspace _workspace;
        private readonly TemporaryHome _home;
        private readonly ApprovalMode _mode;

        public ApprovalContext(ApprovalMode mode)
        {
            _mode = mode;
            _workspace = new TemporaryWorkspace();
            _home = new TemporaryHome();
        }

        public ApprovalPolicy CreatePolicy(
            IApprovalPrompt prompt,
            IApprovalReviewer? reviewer = null,
            string userRequest = "Add a failing test.",
            IReadOnlyList<ChatItem>? conversation = null,
            SkillCatalog? skills = null,
            IReadOnlyList<IApprovalClassifier>? classifiers = null,
            IReadOnlySet<string>? automaticTools = null,
            Func<ToolCall, ToolClassification, ToolClassification>? advise = null,
            ExtendedApprovalReviewer? extended = null,
            IReadOnlySet<string>? readOnlyNetworkTools = null,
            Action<ApprovalDecisionReported>? report = null) =>
            new(
                _mode,
                new Workspace(_workspace.Path),
                new GrantStore(_home.Home),
                prompt,
                reviewer,
                conversation is null
                    ? new StaticApprovalReviewContext(userRequest)
                    : new StaticApprovalReviewContext(conversation),
                classifiers,
                skills,
                automaticTools,
                advise,
                extended,
                readOnlyNetworkTools)
            {
                Report = report
            };

        public void Dispose()
        {
            _workspace.Dispose();
            _home.Dispose();
        }
    }
}
