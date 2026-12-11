using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

using Xunit;

namespace CrystalCode.Display.Tests.Composer;

public sealed class ComposerBufferTests
{
    [Fact]
    public void Handle_TabCyclesModeInTheRequestedDirection()
    {
        var buffer = new ComposerBuffer();
        var tab = new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false);
        var shiftTab = new ConsoleKeyInfo('\t', ConsoleKey.Tab, true, false, false);
        var vtTab = new ConsoleKeyInfo('\t', default, false, false, false);

        Assert.Equal(ComposerAction.CycleMode, buffer.Handle(tab));
        Assert.Equal(ComposerAction.CycleModeBackward, buffer.Handle(shiftTab));
        Assert.Equal(ComposerAction.CycleMode, buffer.Handle(vtTab));
    }

    [Fact]
    public void Project_ShowsTheCustomModeName()
    {
        var buffer = new ComposerBuffer { CustomMode = "audit" };

        var view = buffer.Project(80, 4);

        Assert.StartsWith("audit > ", view.Lines[0].Plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Handle_EnterSubmits_CtrlJInsertsNewline()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("hello");
        var newline = new ConsoleKeyInfo('\n', ConsoleKey.J, false, false, true);
        var enter = new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false);

        Assert.Equal(ComposerAction.None, buffer.Handle(newline));
        Assert.Contains('\n', buffer.Text);
        Assert.Equal(ComposerAction.Submit, buffer.Handle(enter));

        buffer.Replace("queued");
        var vtEnter = new ConsoleKeyInfo('\r', default, false, false, false);
        Assert.Equal(ComposerAction.Submit, buffer.Handle(vtEnter));

        buffer.Replace("hello");
        var unixCtrlJ = new ConsoleKeyInfo('\n', ConsoleKey.Enter, false, false, true);
        Assert.Equal(ComposerAction.None, buffer.Handle(unixCtrlJ));
        Assert.Equal("hello\n", buffer.Text);
    }

    [Fact]
    public void Handle_BackslashEnterInsertsNewlineAtTheCursor()
    {
        var buffer = new ComposerBuffer();
        var enter = new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false);
        buffer.Insert("hello\\");

        Assert.Equal(ComposerAction.None, buffer.Handle(enter));
        Assert.Equal("hello\n", buffer.Text);

        buffer.Replace("a\\b");
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));
        Assert.Equal(ComposerAction.None, buffer.Handle(enter));
        Assert.Equal("a\nb", buffer.Text);

        buffer.Replace("a\\b");
        Assert.Equal(ComposerAction.Submit, buffer.Handle(enter));
    }

    [Fact]
    public void Handle_QuestionWhenEmptyShowsHelp()
    {
        var buffer = new ComposerBuffer();
        var key = new ConsoleKeyInfo('?', ConsoleKey.Oem2, false, false, false);

        Assert.Equal(ComposerAction.ShowHelp, buffer.Handle(key));
    }

    [Fact]
    public void Handle_CtrlVRequestsImagePasteWithoutChangingText()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("inspect ");
        var key = new ConsoleKeyInfo('\x16', ConsoleKey.V, false, false, true);

        var action = buffer.Handle(key);

        Assert.Equal(ComposerAction.PasteImage, action);
        Assert.Equal("inspect ", buffer.Text);
    }

    [Fact]
    public void Handle_WordNavigationAndDeletion()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("hello world test");

        // Ctrl+W deletes word left
        var ctrlW = new ConsoleKeyInfo('\x17', ConsoleKey.W, false, false, true);
        buffer.Handle(ctrlW);
        Assert.Equal("hello world ", buffer.Text);

        // Alt+Backspace deletes word left
        var altBackspace = new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, true, false);
        buffer.Handle(altBackspace);
        Assert.Equal("hello ", buffer.Text);

        // Ctrl+U clears line before cursor
        var ctrlU = new ConsoleKeyInfo('\x15', ConsoleKey.U, false, false, true);
        buffer.Handle(ctrlU);
        Assert.Equal(string.Empty, buffer.Text);
    }

    [Fact]
    public void Handle_ControlBackspaceFollowsHostPlatform()
    {
        var buffer = new ComposerBuffer();
        var chord = new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, true);
        if (OperatingSystem.IsWindows())
        {
            buffer.Insert("hello world");
            buffer.Handle(chord);
            Assert.Equal("hello ", buffer.Text);
            return;
        }

        buffer.Insert("查看其他问题");
        buffer.Handle(chord);
        Assert.Equal("查看其他问", buffer.Text);
    }

    [Fact]
    public void Handle_PlainBackspaceDeletesOneCharacter()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("hello");
        var backspace = new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false);

        buffer.Handle(backspace);

        Assert.Equal("hell", buffer.Text);
    }

    [Theory]
    [InlineData("Audio")]
    [InlineData("Video")]
    [InlineData("Document")]
    public void ReplaceSubmitted_RestoresNumberedResourceMarker(string kind)
    {
        var buffer = new ComposerBuffer();
        var marker = $"\u2063[{kind} #3]";
        buffer.ReplaceSubmitted("inspect " + marker);
        Assert.Equal($"inspect [{kind} #3]", buffer.Text);
        Assert.Equal("inspect " + marker, buffer.SubmissionText);
    }

    [Fact]
    public void ReplaceSubmitted_RestoresTextAndAtomicImageMarkers()
    {
        var buffer = new ComposerBuffer();
        var submitted = "see " + ComposerBuffer.AttachmentMarkerPrefix + "[Image #2]";

        buffer.ReplaceSubmitted(submitted);

        Assert.Equal("see [Image #2]", buffer.Text);
        Assert.Equal(submitted, buffer.SubmissionText);
        Assert.Equal(buffer.Text.Length, buffer.Cursor);

        buffer.Handle(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));

        Assert.Equal("see ", buffer.Text);
        Assert.Equal("see ", buffer.SubmissionText);
    }

    [Fact]
    public void Handle_BackspaceRemovesAtomicImageMarker()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("inspect ");
        buffer.InsertAtomic("[Image #1]");

        buffer.Handle(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));

        Assert.Equal("inspect ", buffer.Text);
        Assert.Equal(buffer.Text.Length, buffer.Cursor);
    }

    [Fact]
    public void Project_ColorsOnlyAttachedMarkerWithTheSameTypedText()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("[Image #1] ");
        buffer.InsertAtomic("[Image #1]");

        var view = buffer.Project(80, 8);

        Assert.Equal("Work > [Image #1] [Image #1]", Assert.Single(view.Lines).Plain);
        Assert.Contains($"[{Theme.Image}]", view.Lines[0].Markup, StringComparison.Ordinal);
        Assert.Equal(1, view.Lines[0].Markup.Split($"[{Theme.Image}]").Length - 1);
        Assert.Equal("[Image #1] " + ComposerBuffer.AttachmentMarkerPrefix + "[Image #1]",
            buffer.SubmissionText);

        buffer.Handle(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));
        Assert.Equal("[Image #1] ", buffer.Text);
        Assert.Equal(buffer.Text, buffer.SubmissionText);

        buffer.Handle(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));
        buffer.Handle(new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false));
        Assert.Equal("[Image #1", buffer.Text);
    }

    [Fact]
    public void Handle_HistoryNavigationRestoresAttachedMarkerIdentity()
    {
        var buffer = new ComposerBuffer();
        buffer.SeedHistory(["older"]);
        buffer.InsertAtomic("[Image #1]");

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.DownArrow, false, false, false));

        Assert.Equal(ComposerBuffer.AttachmentMarkerPrefix + "[Image #1]",
            buffer.SubmissionText);
    }

    [Fact]
    public void Project_ColorsAttachedMarkerOnLaterComposerRow()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("request\n");
        buffer.InsertAtomic("[Image #1]");

        var view = buffer.Project(30, 8);

        Assert.Equal(2, view.Lines.Count);
        Assert.Contains($"[{Theme.Image}]", view.Lines[1].Markup, StringComparison.Ordinal);
        Assert.EndsWith("[Image #1]", view.Lines[1].Plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Handle_ArrowAndDeleteTreatImageMarkerAsOneUnit()
    {
        var buffer = new ComposerBuffer();
        buffer.InsertAtomic("[Image #2]");
        buffer.Insert(" later");
        for (var index = 0; index < " later".Length; index++)
        {
            buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));
        }

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));
        Assert.Equal(0, buffer.Cursor);
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, false, false, false));
        Assert.Equal("[Image #2]".Length, buffer.Cursor);
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.Delete, false, false, false));

        Assert.Equal(" later", buffer.Text);
    }

    [Fact]
    public void Handle_HistoryRecall_CtrlP_CtrlN()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("first prompt");
        buffer.RememberAndClear();

        // Now empty buffer, Ctrl+P recalls previous
        var ctrlP = new ConsoleKeyInfo('\x10', ConsoleKey.P, false, false, true);
        buffer.Handle(ctrlP);
        Assert.Equal("first prompt", buffer.Text);

        // Ctrl+N goes back forward to empty
        var ctrlN = new ConsoleKeyInfo('\x0E', ConsoleKey.N, false, false, true);
        buffer.Handle(ctrlN);
        Assert.Equal(string.Empty, buffer.Text);
    }

    [Fact]
    public void Handle_EmptyUpRecallsHistoryAndDownRestoresDraft()
    {
        var buffer = new ComposerBuffer();
        buffer.SeedHistory(["older", "newer"]);
        buffer.Insert("draft");
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("newer", buffer.Text);
        Assert.Equal(0, buffer.Cursor);
        Assert.True(buffer.BrowsingHistory);

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.DownArrow, false, false, false));
        Assert.Equal("draft", buffer.Text);
        Assert.Equal(4, buffer.Cursor);
        Assert.False(buffer.BrowsingHistory);
    }

    [Fact]
    public void Handle_EmptyPromptUpRecallsLatestSubmission()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("previous prompt");
        buffer.RememberAndClear();

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));

        Assert.Equal("previous prompt", buffer.Text);
    }

    [Fact]
    public void Handle_ArrowsMoveWithinMultilineBeforeHistory()
    {
        var buffer = new ComposerBuffer();
        buffer.SeedHistory(["history"]);
        buffer.Insert("one\ntwo\nthree");
        buffer.Project(40, 8);

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("one\ntwo\nthree", buffer.Text);
        Assert.Equal("one\ntwo".Length, buffer.Cursor);

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal(3, buffer.Cursor);

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("history", buffer.Text);
    }

    [Fact]
    public void Handle_ArrowsMoveAcrossWrappedRows()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("abcdefghijklmnop");
        buffer.Project(16, 8);

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));

        Assert.Equal("abcdefghijklmnop", buffer.Text);
        Assert.True(buffer.Cursor < buffer.Text.Length);
    }

    [Fact]
    public void ForgetImageHistory_DropsEntriesWithImageMarkers()
    {
        var buffer = new ComposerBuffer();
        buffer.InsertAtomic("[Image #1]");
        buffer.RememberAndClear();
        buffer.Insert("text");
        buffer.RememberAndClear();

        buffer.ForgetImageHistory();
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("text", buffer.Text);
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("text", buffer.Text);
    }

    [Fact]
    public void Project_EmptyKeepsPromptAndPlaceholderOnOneLine()
    {
        var buffer = new ComposerBuffer();
        var view = buffer.Project(40, 8);

        Assert.Single(view.Lines);
        Assert.StartsWith("Work > ", view.Lines[0].Plain, StringComparison.Ordinal);
        Assert.Contains("Ask anything", view.Lines[0].Plain, StringComparison.Ordinal);
        Assert.True(TextWidth.Measure(view.Lines[0].Plain) <= 40);
        Assert.Equal(0, view.CursorRow);
        Assert.Equal(TextWidth.Measure("Work > "), view.CursorColumn);
    }

    [Fact]
    public void Project_UsesTheVisibleComposerRowsWhenOtherRegionsConsumeSpace()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("one\ntwo\nthree\nfour\nfive\nsix\nseven\neight");
        var initial = buffer.Project(80, ShellLayout.MaxComposerRows);
        var regions = ShellLayout.Measure(
            80, 24, initial.Lines.Count, overlayWanted: 8, queueWanted: 8, progressWanted: 1);
        var visible = buffer.Project(80, regions.ComposerRows);
        var frame = FrameRows.Assemble(regions, [], [], PaintLine.Blank, [], visible);

        Assert.Equal(3, regions.ComposerRows);
        Assert.Equal(3, visible.Lines.Count);
        Assert.StartsWith("\u2502 eight", visible.Lines[1].Plain);
        Assert.Equal(1, visible.CursorRow);
        Assert.StartsWith("\u2502 eight", frame[regions.ComposerTop + visible.CursorRow].Plain);
    }

    [Fact]
    public void Project_DrawsBorderOnceTheTextReachesThreeRows()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("one\ntwo");
        Assert.StartsWith("Work > ", buffer.Project(40, 8).Lines[0].Plain);

        buffer.Insert("\nthree");
        var view = buffer.Project(40, 8);

        Assert.Equal(5, view.Lines.Count);
        Assert.StartsWith("\u256d\u2500 Work ", view.Lines[0].Plain);
        Assert.StartsWith("\u2502 three", view.Lines[3].Plain);
        Assert.StartsWith("\u2570", view.Lines[4].Plain);
        Assert.All(view.Lines, line => Assert.Equal(40, TextWidth.Measure(line.Plain)));
        Assert.Equal(3, view.CursorRow);
        Assert.Equal(2 + 5, view.CursorColumn);
    }

    [Fact]
    public void Project_ExpandsPastedTabsWithoutChangingSubmission()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("a\tb");

        var view = buffer.Project(80, 8);

        Assert.Equal("a\tb", buffer.SubmissionText);
        Assert.Equal("Work > a    b", Assert.Single(view.Lines).Plain);
        Assert.DoesNotContain('\t', view.Lines[0].Markup);
        Assert.Equal(TextWidth.Measure(view.Lines[0].Plain), view.CursorColumn);
    }

    [Fact]
    public void Project_ReservesTheLastColumnForTheEndCursor()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("abcdefgh");

        var view = buffer.Project(16, 8);

        Assert.Equal(15, TextWidth.Measure(Assert.Single(view.Lines).Plain));
        Assert.Equal(15, view.CursorColumn);
    }
}
