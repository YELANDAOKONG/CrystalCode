using Crystal.Tools;

using CrystalCode.Display.Paint;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;

using Xunit;
using CrystalCode.Terminal.Approvals;

namespace CrystalCode.Tests.Terminal.Approvals;

public sealed class ApprovalCardTests
{
    [Fact]
    public void Field_UsesTitleCaseLabelsAndValues()
    {
        Assert.Equal("Outcome  Allow", ApprovalCard.Field("Outcome", "allow"));
        Assert.Equal("Authority  High", ApprovalCard.Field("Authority", "high"));
        Assert.Equal("Status  Allowed", ApprovalCard.Field("Status", "allowed"));
    }

    [Fact]
    public void ActionLine_UsesPathNotRawJson()
    {
        var call = JsonToolCall(
            "1",
            WriteTool.ToolName,
            """{"path":"src/App.cs","contents":"x"}""");

        var line = ApprovalCard.ActionLine(call);

        Assert.Equal("Write  src/App.cs", line);
    }

    [Fact]
    public void PassLines_IncludesHostRiskAuthorityAndReview()
    {
        var classification = new ToolClassification(
            Risk.Write,
            Authority.Workspace,
            "Write workspace file");
        var review = new ApprovalReviewVerdict(
            "allow",
            ReviewRiskLevel.Low,
            ReviewAuthorization.High,
            "Adds the requested test.");

        var call = JsonToolCall(
            "1",
            WriteTool.ToolName,
            """{"path":"src/App.cs","contents":"x"}""");
        var lines = ApprovalCard.PassLines(call, classification, ApprovalPassReason.Review, review);

        Assert.Equal("Write  src/App.cs", lines[0]);
        Assert.Contains("Status  Allowed", lines);
        Assert.Contains("Reason  Review", lines);
        Assert.Contains("Risk  Write", lines);
        Assert.Contains("Authority  Workspace", lines);
        Assert.Contains("Write workspace file", lines);
        Assert.Contains("Outcome  Allow", lines);
        Assert.Contains("Risk  Low", lines);
        Assert.Contains("Authority  High", lines);
        Assert.Contains("Adds the requested test.", lines);
        Assert.DoesNotContain(lines, line => line.Contains("Auth  ", StringComparison.Ordinal));
    }

    [Fact]
    public void PassLines_ListsTheExtendedReviewAfterThePrimaryReview()
    {
        var classification = new ToolClassification(Risk.Write, Authority.Workspace, "Run a command");
        var call = JsonToolCall("1", "bash", """{"command":"dotnet test"}""");

        var lines = ApprovalCard.PassLines(
            call,
            classification,
            ApprovalPassReason.Extended,
            ApprovalReviewVerdict.Allow("The user asked for tests."),
            ApprovalReviewVerdict.Allow("Nothing unsafe."));

        Assert.Contains("Reason  Extended Review", lines);
        var primary = lines.ToList().IndexOf("The user asked for tests.");
        var label = lines.ToList().IndexOf("Extended review");
        var extended = lines.ToList().IndexOf("Nothing unsafe.");
        Assert.True(primary >= 0 && primary < label && label < extended);
    }

    [Fact]
    public void PassWidget_RendersAlignedTitleCaseFields()
    {
        var classification = new ToolClassification(
            Risk.Write,
            Authority.Workspace,
            "Write workspace file");
        var review = new ApprovalReviewVerdict(
            "allow",
            ReviewRiskLevel.Low,
            ReviewAuthorization.High,
            "Adds the requested test.");
        var call = JsonToolCall(
            "1",
            WriteTool.ToolName,
            """{"path":"src/App.cs","contents":"x"}""");

        var lines = WidgetPaint.Plain(
            ApprovalCard.PassWidget(call, classification, ApprovalPassReason.Review, review),
            72);
        var text = string.Join('\n', lines);

        Assert.Contains("Write  src/App.cs", text, StringComparison.Ordinal);
        Assert.Contains("Status", text, StringComparison.Ordinal);
        Assert.Contains("Allowed", text, StringComparison.Ordinal);
        Assert.Contains("Authority", text, StringComparison.Ordinal);
        Assert.Contains("Workspace", text, StringComparison.Ordinal);
        Assert.Contains("Outcome", text, StringComparison.Ordinal);
        Assert.Contains("Allow", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Auth  ", text, StringComparison.Ordinal);
        Assert.Contains("+x", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AskWidget_IncludesEditDiffPreview()
    {
        var classification = new ToolClassification(
            Risk.Write,
            Authority.Workspace,
            "Edit workspace file");
        var call = JsonToolCall(
            "1",
            EditTool.ToolName,
            """{"path":"src/App.cs","old_string":"a","new_string":"b"}""");

        var text = string.Join(
            '\n',
            WidgetPaint.Plain(ApprovalCard.AskWidget(call, classification), 72));

        Assert.Contains("-a", text, StringComparison.Ordinal);
        Assert.Contains("+b", text, StringComparison.Ordinal);
        Assert.Contains("Y Once", text, StringComparison.Ordinal);
        Assert.Contains("R Deny + reason", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("privileged", "workspace", false)]
    [InlineData("write", "outside_workspace", false)]
    [InlineData("forbidden", "privileged_escalation", false)]
    [InlineData("write", "workspace", true)]
    public void AskWidget_RestrictedClassification_OffersOnceOnly(string risk, string authority, bool requirePrompt)
    {
        var classification = new ToolClassification(new Risk(risk), new Authority(authority), "Patch", requirePrompt);
        var text = string.Join('\n', WidgetPaint.Plain(
            ApprovalCard.AskWidget(JsonToolCall("1", "patchsite", "{}"), classification), 100));

        Assert.Contains("Y Once", text, StringComparison.Ordinal);
        Assert.Contains("N Deny", text, StringComparison.Ordinal);
        Assert.Contains("R Deny + reason", text, StringComparison.Ordinal);
        Assert.DoesNotContain("S Session", text, StringComparison.Ordinal);
        Assert.DoesNotContain("A Always", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AskWidget_ReviewerEscalation_OffersDenialReason(bool extended, bool failed)
    {
        const string rationale = "Needs your input.";
        var call = JsonToolCall("1", BashTool.ToolName, """{"command":"dotnet test"}""");
        var classification = new ToolClassification(Risk.Write, Authority.Workspace, "Run a command");
        var review = failed
            ? ApprovalReviewVerdict.Failure(rationale)
            : new ApprovalReviewVerdict("ask", ReviewRiskLevel.Low, ReviewAuthorization.Low, rationale);
        var text = string.Join('\n', WidgetPaint.Plain(ApprovalCard.AskWidget(
            call, classification, extended ? ApprovalReviewVerdict.Allow("Looks safe.") : review,
            extended ? review : null), 100));

        Assert.Contains(rationale, text, StringComparison.Ordinal);
        Assert.Contains("R Deny + reason", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DenialReasonWidget_ShowsActionsAndTreatsReasonAsLiteralText()
    {
        var call = JsonToolCall("1", WriteTool.ToolName, """{"path":"src/App.cs","contents":"x"}""");
        var lines = WidgetPaint.Lines(ApprovalCard.DenialReasonWidget(call, "[a]\u001b", 3), 48);
        var text = string.Join('\n', lines.Select(static line => line.Plain));

        Assert.Contains("Denial reason", text, StringComparison.Ordinal);
        Assert.Contains("Write  src/App.cs", text, StringComparison.Ordinal);
        Assert.Contains("Shared with the model", text, StringComparison.Ordinal);
        Assert.Contains("[a]|\\x1b", text, StringComparison.Ordinal);
        Assert.Contains("Enter Deny  ·  Esc Back", text, StringComparison.Ordinal);
        Assert.All(lines, line => Assert.False(TerminalText.HasControls(line.Markup)));
    }

    [Fact]
    public void AskWidget_ShowsHiddenCharactersAsTextAndPaintsNoControls()
    {
        var classification = new ToolClassification(
            Risk.Privileged,
            Authority.Workspace,
            "Runs a shell command\u001b[2K");
        var review = new ApprovalReviewVerdict(
            "ask",
            ReviewRiskLevel.High,
            ReviewAuthorization.Low,
            "Needs a look\u001b]0;x\u0007");
        var call = JsonToolCall(
            "1",
            BashTool.ToolName,
            """{"command":"echo safe\u001b[1G\u001b[2Kls"}""");

        var lines = WidgetPaint.Lines(ApprovalCard.AskWidget(call, classification, review), 100);

        var all = string.Join('\n', lines.Select(static line => line.Plain));
        Assert.Contains("echo safe\\x1b[1G\\x1b[2Kls", all, StringComparison.Ordinal);
        Assert.Contains("Runs a shell command\\x1b[2K", all, StringComparison.Ordinal);
        foreach (var line in lines)
        {
            Assert.False(TerminalText.HasControls(line.Markup));
            Assert.False(TerminalText.HasControls(line.Plain));
        }
    }
}
