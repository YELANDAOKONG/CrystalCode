using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;

using Xunit;

namespace CrystalCode.Display.Tests.Transcript;

public sealed class TranscriptLogTests
{
    [Fact]
    public void ToggleProcess_CollapsesOnlyTheSelectedSectionAndKeepsErrors()
    {
        var log = new TranscriptLog(foldable: true);
        log.Add(TranscriptKind.Thinking, "Inspecting the command");
        log.Add(TranscriptKind.Tool, "search *.cs");
        log.Add(TranscriptKind.Error, "Tool failed");
        log.Add(TranscriptKind.Thinking, "Trying again");
        log.Add(TranscriptKind.Assistant, "Here is the answer");

        var first = log.ProcessHeaders(80)[0];
        var detail = log.MarkAt(80, first.Row + 2);
        log.ToggleProcess(first.Id);
        var lines = log.BuildLines(80);

        Assert.Equal("  > Process · 1 Thinking block · 1 Tool call", lines[first.Row].Plain);
        Assert.Equal(first.Row, log.RowOf(80, detail));
        Assert.DoesNotContain(lines, line => line.Plain.Contains("Inspecting the command", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("Tool failed", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("Trying again", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("Here is the answer", StringComparison.Ordinal));

        log.ToggleProcess(first.Id);
        Assert.Contains(log.BuildLines(55), line => line.Plain.Contains("Inspecting the command", StringComparison.Ordinal));
    }

    [Fact]
    public void CommitLive_PreservesTheSelectedProcessIdentityAndFold()
    {
        var log = new TranscriptLog(foldable: true);
        log.AppendLive(TranscriptKind.Thinking, "Thinking live");
        var live = Assert.Single(log.ProcessHeaders(80));
        log.ToggleProcess(live.Id);
        log.AppendLive(TranscriptKind.Thinking, " with another delta");
        Assert.Equal("  > Process · 1 Thinking block", Assert.Single(log.BuildLines(80)).Plain);

        log.CommitLive();
        log.Add(TranscriptKind.Tool, "search *.cs");
        Assert.Equal(live, Assert.Single(log.ProcessHeaders(60)));
        Assert.Equal("  > Process · 1 Thinking block · 1 Tool call", Assert.Single(log.BuildLines(60)).Plain);

        log.ToggleProcess(live.Id);
        Assert.Contains(log.BuildLines(60), line => line.Plain.Contains("another delta", StringComparison.Ordinal));
    }

    [Fact]
    public void ProcessHeaders_OmitsSectionsHiddenByVerbosity()
    {
        var log = new TranscriptLog(foldable: true) { VerboseThinking = false, VerboseCalls = false };
        log.Add(TranscriptKind.Thinking, "Hidden reasoning");
        log.Add(TranscriptKind.Tool, "Hidden call");
        Assert.Empty(log.ProcessHeaders(80));
        Assert.Empty(log.BuildLines(80));
    }

    [Fact]
    public void CompleteProcessTurn_CollapsesConfiguredSectionsAndReopensThemOnNextTurn()
    {
        var log = new TranscriptLog(foldable: true);
        log.SetDisplaySettings(new TranscriptDisplaySettings(
            Thinking: AutoFoldMode.CollapseWhenDone,
            ReopenOnNewReply: true));
        log.BeginProcessTurn();
        log.Add(TranscriptKind.Thinking, "First turn reasoning");
        var first = Assert.Single(log.ProcessHeaders(80));
        log.CompleteProcessTurn();
        Assert.StartsWith("  > Process", log.BuildLines(80)[first.Row].Plain);

        log.BeginProcessTurn();
        log.BreakProcess();
        Assert.StartsWith("  v Process", log.BuildLines(80)[first.Row].Plain);
        log.Add(TranscriptKind.Thinking, "Second turn reasoning");
        log.CompleteProcessTurn();
        var headers = log.ProcessHeaders(80);
        Assert.StartsWith("  > Process", log.BuildLines(80)[headers[0].Row].Plain);
        Assert.StartsWith("  > Process", log.BuildLines(80)[headers[1].Row].Plain);
    }

    [Fact]
    public void AppendNewProcess_KeepsOnlyLatestConfiguredCategoryExpanded()
    {
        var log = new TranscriptLog(foldable: true);
        log.SetDisplaySettings(new TranscriptDisplaySettings(Thinking: AutoFoldMode.KeepLatest));
        log.Add(TranscriptKind.Thinking, "Older thinking");
        log.Add(TranscriptKind.Assistant, "An answer in between");
        log.Add(TranscriptKind.Thinking, "Latest thinking");

        var headers = log.ProcessHeaders(80);
        var lines = log.BuildLines(80);
        Assert.StartsWith("  > Process", lines[headers[0].Row].Plain);
        Assert.StartsWith("  v Process", lines[headers[1].Row].Plain);
    }

    [Fact]
    public void RemoveLast_DropsOnlyATrailingUserEntry()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Note, "older");
        log.Add(TranscriptKind.User, "oops");

        Assert.True(log.RemoveLast(TranscriptKind.User));
        Assert.False(log.RemoveLast(TranscriptKind.User));

        var lines = log.BuildLines(40);
        Assert.Contains(lines, line => line.Plain.Contains("older", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Plain.Contains("oops", StringComparison.Ordinal));
    }

    [Fact]
    public void RemoveUserBeforeNotes_DropsTheUserLineAndKeepsTheNote()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.User, "oops");
        log.Add(TranscriptKind.Note, "status");

        Assert.True(log.RemoveUserBeforeNotes("oops"));

        var lines = log.BuildLines(40);
        Assert.Contains(lines, line => line.Plain.Contains("status", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Plain.Contains("oops", StringComparison.Ordinal));
    }

    [Fact]
    public void RemoveUserBeforeNotes_LeavesTheUserLineWhenAssistantTextFollows()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.User, "oops");
        log.Add(TranscriptKind.Assistant, "answer");

        Assert.False(log.RemoveUserBeforeNotes("oops"));

        var lines = log.BuildLines(40);
        Assert.Contains(lines, line => line.Plain.Contains("oops", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("answer", StringComparison.Ordinal));
    }

    [Fact]
    public void RemoveLast_KeepsTheUserEntryWhenLiveOutputFollowsIt()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.User, "oops");
        log.AppendLive(TranscriptKind.Assistant, "hi");

        Assert.False(log.RemoveLast(TranscriptKind.User));

        var lines = log.BuildLines(40);
        Assert.Contains(lines, line => line.Plain.Contains("oops", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("hi", StringComparison.Ordinal));
    }

    [Fact]
    public void Viewport_KeepsLatestRows()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Note, "one");
        log.Add(TranscriptKind.Note, "two");
        log.Add(TranscriptKind.Note, "three");

        var view = log.Viewport(20, 2, scrollBack: 0);

        Assert.Equal(2, view.Count);
        Assert.Contains("two", view[0].Plain, StringComparison.Ordinal);
        Assert.Contains("three", view[1].Plain, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLines_RendersCommittedAssistantAsMarkdown()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Assistant, "# Head");

        var lines = log.BuildLines(40);

        Assert.Contains(lines, line => line.Markup.Contains(Theme.Heading, StringComparison.Ordinal));
    }

    [Fact]
    public void BuildLines_RendersLiveAssistantAsMarkdown()
    {
        var log = new TranscriptLog();
        log.AppendLive(TranscriptKind.Assistant, "# Head");

        var lines = log.BuildLines(40);

        Assert.Contains(lines, line => line.Markup.Contains(Theme.Heading, StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Plain.Contains("Head", StringComparison.Ordinal));
    }

    [Fact]
    public void DiscardLive_DropsUncommittedText()
    {
        var log = new TranscriptLog();
        log.AppendLive(TranscriptKind.Assistant, "partial");
        log.DiscardLive();
        log.Add(TranscriptKind.Note, "kept");

        var text = string.Join('\n', log.BuildLines(40).Select(line => line.Plain));

        Assert.DoesNotContain("partial", text, StringComparison.Ordinal);
        Assert.Contains("kept", text, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLines_FramesUserMessage()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.User, "hello");

        var text = string.Join('\n', log.BuildLines(40).Select(line => line.Plain));

        Assert.Contains("You", text, StringComparison.Ordinal);
        Assert.Contains("hello", text, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLines_FramesCompactionSummary()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Summary, "## Objective\n- Continue.");

        var text = string.Join('\n', log.BuildLines(48).Select(line => line.Plain));

        Assert.Contains("╭", text, StringComparison.Ordinal);
        Assert.Contains("Earlier context", text, StringComparison.Ordinal);
        Assert.Contains("## Objective", text, StringComparison.Ordinal);
        Assert.Contains("╰", text, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLines_LiveThinkingAppendMatchesTheFullCard()
    {
        const int width = 36;
        var text = "stroke-width=\"22\" fill=\"none\" and more text that should wrap onto the next visual row\n"
            + "hi " + new string('你', 12) + "\n\n"
            + "supercalifragilisticexpialidocious-token";
        var log = new TranscriptLog();
        for (var i = 0; i < text.Length;)
        {
            var take = Math.Min(3, text.Length - i);
            log.AppendLive(TranscriptKind.Thinking, text.Substring(i, take));
            i += take;
            _ = log.BuildLines(width);
        }

        var actual = string.Join('\n', log.BuildLines(width).Select(line => line.Markup));
        var expected = string.Join(
            '\n',
            WidgetPaint.Lines(TranscriptCard.TryCreate(TranscriptKind.Thinking, text)!, width)
                .Select(line => line.Markup));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Viewport_LiveThinkingScrollsWithoutLosingTheTail()
    {
        var log = new TranscriptLog();
        var text = string.Join('\n', Enumerable.Range(0, 40).Select(i => "line " + i));
        log.AppendLive(TranscriptKind.Thinking, text);

        var tail = log.Viewport(40, 8, scrollBack: 0);
        var head = log.Viewport(40, 8, scrollBack: 10_000);

        Assert.Contains("line 39", tail[^2].Plain, StringComparison.Ordinal);
        Assert.Contains("Thinking", head[0].Plain, StringComparison.Ordinal);
        Assert.Contains("line 0", string.Join('\n', head.Select(line => line.Plain)), StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLines_ExpandsTabsInsideAThinkingCard()
    {
        var log = new TranscriptLog();
        log.AppendLive(TranscriptKind.Thinking, "a\tb");

        var plain = string.Join('\n', log.BuildLines(40).Select(line => line.Plain));

        Assert.Contains("a    b", plain, StringComparison.Ordinal);
        Assert.Contains("│", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_StripsAnsiAndKeepsTheVisibleText()
    {
        var log = new TranscriptLog();
        log.Add(TranscriptKind.Note, "\u001b[31mhello\u001b[0m");

        var text = string.Join('\n', log.BuildLines(40).Select(line => line.Plain));

        Assert.Contains("hello", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AppendLive_JoinsASplitCarriageReturnWithoutABlankLine()
    {
        var log = new TranscriptLog();
        Assert.Equal("hello", log.AppendLive(TranscriptKind.Assistant, "hello\r"));
        Assert.Equal("\nworld", log.AppendLive(TranscriptKind.Assistant, "\nworld"));

        var lines = log.BuildLines(80);
        var text = string.Join("\n", lines.Select(line => line.Plain));

        Assert.Contains("hello", text, StringComparison.Ordinal);
        Assert.Contains("world", text, StringComparison.Ordinal);
        Assert.DoesNotContain(lines, line => line.Plain.Trim().Length == 0);
    }

    [Fact]
    public void AppendLive_JoinsASplitEscapeWithoutRewritingEarlierText()
    {
        var log = new TranscriptLog();
        log.AppendLive(TranscriptKind.Thinking, "keep\u001b[3");
        log.AppendLive(TranscriptKind.Thinking, "1m");

        var plain = string.Join('\n', log.BuildLines(40).Select(line => line.Plain));

        Assert.Contains("keep", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", plain, StringComparison.Ordinal);
    }
}
