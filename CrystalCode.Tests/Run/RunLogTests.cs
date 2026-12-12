using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Run;

using Xunit;

namespace CrystalCode.Tests.Run;

public sealed class RunLogTests
{
    [Fact]
    public void OnEvent_PrintsTheReplyThenEachToolWithItsResult()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: true);
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "trace")));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "Looking.")));
        log.OnEvent(new ToolCallsIssued(
        [
            JsonToolCall("1", "read", """{"path":"a.cs"}"""),
            JsonToolCall("2", "read", """{"path":"b.cs"}""")
        ]));
        log.OnEvent(new ToolResultsReceived(
        [
            new ToolResult("2", "missing", ToolResultStatus.Failure),
            new ToolResult("1", "one\ntwo", ToolResultStatus.Success)
        ]));

        var text = output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var thinking = text.IndexOf("[Thinking]", StringComparison.Ordinal);
        var assistant = text.IndexOf("[Assistant]", StringComparison.Ordinal);
        var reply = text.IndexOf("Looking.", StringComparison.Ordinal);
        var missing = text.IndexOf("[Read] b.cs", StringComparison.Ordinal);
        var found = text.IndexOf("[Read] a.cs", StringComparison.Ordinal);
        Assert.True(thinking >= 0 && thinking < assistant && assistant < reply && reply < missing && missing < found);
        Assert.Contains("[Thinking]\ntrace\n\n[Assistant]\nLooking.\n\n[Read] b.cs\n  missing", text, StringComparison.Ordinal);
        Assert.Contains("[Read] a.cs\n  one\n  two", text, StringComparison.Ordinal);
        Assert.Contains("trace", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nResult", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnEvent_OmitsThinkingUnlessRequested()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: false);
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "trace-not-for-ci")));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "Hello there.")));
        log.OnEvent(new ToolCallsIssued([]));

        var text = output.ToString();
        Assert.Contains("Hello there.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("trace-not-for-ci", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[Thinking]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[Assistant]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnEvent_SeparatesAMultiParagraphThinkingBlockFromTheReply()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: true);
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(
                0,
                0,
                0,
                ReasoningTextKind.Trace,
                "Look at the file.\n\nThe function returns early.")));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "The function returns early.")));
        log.OnEvent(new ToolCallsIssued([]));

        var text = output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var expected = """
            [Thinking]
            Look at the file.

            The function returns early.

            [Assistant]
            The function returns early.
            """.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Equal(
            text.IndexOf("[Assistant]", StringComparison.Ordinal),
            text.LastIndexOf("[Assistant]", StringComparison.Ordinal));
    }

    [Fact]
    public void OnEvent_SeparatesStreamedReasoningSummaries()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: true);
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Summary, "**One**")));
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(0, 0, 1, ReasoningTextKind.Summary, "**Two**")));
        log.OnEvent(new ToolCallsIssued([]));

        var text = output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal("[Thinking]\n**One**\n\n**Two**\n", text);
    }

    [Fact]
    public void OnEvent_LabelsAReplyWhenThinkingIsShownButAbsent()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: true);
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "Done.")));
        log.OnEvent(new ToolCallsIssued([]));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "\n")));
        log.OnEvent(new ToolCallsIssued([]));

        var text = output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal("[Assistant]\nDone.\n", text);
    }

    [Fact]
    public void OnEvent_ShortensALongReadUnderItsCall()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: false);
        var lines = new string[14];
        for (var index = 0; index < lines.Length; index++)
        {
            lines[index] = "L" + index.ToString("00");
        }

        log.OnEvent(new ToolCallsIssued(
        [
            JsonToolCall("1", "read", """{"path":"notes.txt"}""")
        ]));
        log.OnEvent(new ToolResultsReceived(
        [
            new ToolResult("1", string.Join('\n', lines), ToolResultStatus.Success)
        ]));

        var text = output.ToString();
        Assert.Contains("[Read] notes.txt", text, StringComparison.Ordinal);
        Assert.Contains("L00", text, StringComparison.Ordinal);
        Assert.DoesNotContain("L13", text, StringComparison.Ordinal);
        Assert.Contains("<2 lines omitted>", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnEvent_ReportsRoundsApprovalsCompactionAndRunUsage()
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: false);
        log.OnEvent(new ModelRoundStarted());
        log.OnEvent(new ApprovalReviewing(
            new ToolCall("c1", "bash", "{}", ToolInputKind.Text), ApprovalReviewStage.Primary));
        log.OnEvent(new ApprovalDecisionReported("c1", "policy", "allow", "policy"));
        log.OnEvent(new OperatorInputUnavailable("question", "q1"));
        log.OnEvent(new CompactionStarted("compact-1", Manual: true));
        log.OnEvent(new CompactionFinished("compact-1", "completed", null));
        log.OnEvent(new StreamReceived(new ChatTextDelta(0, 0, ChatRole.Assistant, "Done.")));
        log.OnEvent(new ModelRoundFinished("completed", new TokenUsage(10, 3, 1)));
        log.OnEvent(new TurnFinished(
            new TurnResult(TurnStopReason.Completed, 1, 1, new TokenUsage(10, 3, 1), [], new TokenUsage(20, 5, 2)),
            new TokenUsage(10, 3, 1),
            new TokenUsage(20, 5, 2),
            128_000));
        log.Finish(new RunResult(RunExit.Completed, "completed"));

        var text = output.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("[Approval]\nReviewing bash (Primary)", text, StringComparison.Ordinal);
        Assert.Contains("[Approval]\nPolicy: Allow", text, StringComparison.Ordinal);
        Assert.Contains("[Input Unavailable]\nquestion", text, StringComparison.Ordinal);
        Assert.Contains("[Compaction]\nStarted (Manual)", text, StringComparison.Ordinal);
        Assert.Contains("[Compaction]\nCompleted", text, StringComparison.Ordinal);
        Assert.Contains("[Round (1)]\nCompleted · Input 10 / Output 3 / Reasoning 1", text, StringComparison.Ordinal);
        Assert.Contains("[Turn]\nCompleted · 1 model calls · 1 tool calls · Turn Input 20 / Output 5 / Reasoning 2 · Session Input 20 / Output 5 / Reasoning 2", text, StringComparison.Ordinal);
        Assert.Contains("[Run]\nCompleted", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RichFormatting_ColorsHeadingsOnlyWhenEnabled(bool colorOutput)
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: false, richFormatting: true, colorOutput: colorOutput);
        log.OnEvent(new ModelRoundStarted());
        log.OnEvent(new ModelRoundFinished("completed", null));

        var text = output.ToString();
        Assert.Contains("[Round (1)]", text, StringComparison.Ordinal);
        Assert.Contains("  Completed", text, StringComparison.Ordinal);
        if (colorOutput)
        {
            Assert.Contains("\u001b[", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("\u001b[", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RichFormatting_RendersAssistantMarkdownAndKeepsToolTextLiteral(bool showThinking)
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking, richFormatting: true);
        log.OnEvent(new StreamReceived(
            new ChatReasoningTextDelta(0, 0, 0, ReasoningTextKind.Trace, "**Trace**")));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant, "# Summary\n- **up")));
        log.OnEvent(new StreamReceived(
            new ChatTextDelta(0, 0, ChatRole.Assistant,
                "dated**\n\n| Name | Status |\n| --- | --- |\n| Build | passed |\n\n"
                + "```diff\n+ [green]new[/]\n-old\n```")));
        log.OnEvent(new ToolCallsIssued(
            [JsonToolCall("read", "read", """{"path":"report.md"}""")]));
        log.OnEvent(new ApprovalDecisionReported("read", "policy", "allow", "policy"));
        log.OnEvent(new ToolResultsReceived(
            [new ToolResult("read", "**literal** [green]log[/]\u001b[31m", ToolResultStatus.Success)]));
        log.Finish(new RunResult(RunExit.Completed, "completed"));

        var text = output.ToString();
        Assert.Contains("# Summary", text, StringComparison.Ordinal);
        Assert.Contains("* updated", text, StringComparison.Ordinal);
        Assert.Contains("Build  passed", text, StringComparison.Ordinal);
        Assert.Contains("+ [green]new[/]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("```", text, StringComparison.Ordinal);
        Assert.DoesNotContain("**updated**", text, StringComparison.Ordinal);
        Assert.Contains("│ [Approval]", text, StringComparison.Ordinal);
        Assert.Contains("│ [Read] report.md", text, StringComparison.Ordinal);
        Assert.Contains("│ **literal** [green]log[/]", text, StringComparison.Ordinal);
        Assert.Contains("│ [Run]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
        Assert.Equal(showThinking, text.Contains("[Assistant]", StringComparison.Ordinal));
        Assert.Equal(showThinking, text.Contains("**Trace**", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(24, true)]
    public void RichFormatting_KeepsCardContentAtNarrowWidths(int width, bool hasBorder)
    {
        var output = new StringWriter();
        var log = new RunLog(output, showThinking: false, richFormatting: true, outputWidth: width);
        log.OnEvent(new OperatorInputUnavailable("question", "q1"));
        log.Finish(new RunResult(RunExit.Denied, "denied"));

        var text = output.ToString();
        Assert.Equal(hasBorder, text.Contains('╭'));
        Assert.Contains("[Input Unavailable]", text, StringComparison.Ordinal);
        Assert.Contains("question", text, StringComparison.Ordinal);
        Assert.Contains("Denied", text, StringComparison.Ordinal);
    }
}
