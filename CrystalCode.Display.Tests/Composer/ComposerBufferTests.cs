using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

using Xunit;

namespace CrystalCode.Display.Tests.Composer;

public sealed class ComposerBufferTests
{
    [Fact]
    public void Click_WideText_UsesScreenColumnsAndPreservesGraphemes()
    {
        var buffer = new ComposerBuffer();
        buffer.ReplaceText("中e\u0301x");
        var view = buffer.Project(80, 8);
        buffer.Click(0, view.CursorColumn - 1);
        buffer.Insert("!");
        Assert.Equal("中e\u0301!x", buffer.Text);
    }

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

        buffer.ReplaceText("queued");
        var vtEnter = new ConsoleKeyInfo('\r', default, false, false, false);
        Assert.Equal(ComposerAction.Submit, buffer.Handle(vtEnter));

        buffer.ReplaceText("hello");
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

        buffer.ReplaceText("a\\b");
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false));
        Assert.Equal(ComposerAction.None, buffer.Handle(enter));
        Assert.Equal("a\nb", buffer.Text);

        buffer.ReplaceText("a\\b");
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
    public void Handle_CtrlVRequestsAttachmentPasteWithoutChangingText()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("inspect ");
        var key = new ConsoleKeyInfo('\x16', ConsoleKey.V, false, false, true);

        var action = buffer.Handle(key);

        Assert.Equal(ComposerAction.PasteAttachment, action);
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

    [Fact]
    public void Project_PutsAttachmentsAboveBodyAndLeavesLookalikeTextUnstyled()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("[Image #1]");
        buffer.InsertAttachment("Image", 1);
        buffer.Insert("\nbody");
        buffer.InsertAttachment("Audio", 2);

        var view = buffer.Project(80, 8);

        Assert.Equal("Attachments: [Image #1] [Audio #2]", view.Lines[0].Plain);
        Assert.Contains($"[{Theme.Image}]", view.Lines[0].Markup, StringComparison.Ordinal);
        Assert.Equal("Work > [Image #1]", view.Lines[1].Plain);
        Assert.DoesNotContain($"[{Theme.Image}]", view.Lines[1].Markup, StringComparison.Ordinal);
        Assert.EndsWith("body", view.Lines[2].Plain, StringComparison.Ordinal);
        Assert.Equal(2, view.CursorRow);
    }

    [Fact]
    public void Project_KeepsAttachmentRowInsideTheBorder()
    {
        var buffer = new ComposerBuffer();
        buffer.InsertAttachment("Document", 3);
        buffer.Insert("one\ntwo\nthree");

        var view = buffer.Project(40, 8);

        Assert.StartsWith("╭", view.Lines[0].Plain);
        Assert.StartsWith("│ Attachments: [Document #3]", view.Lines[1].Plain);
        Assert.StartsWith("│ one", view.Lines[2].Plain);
        Assert.Equal(4, view.CursorRow);
    }

    [Fact]
    public void Handle_RemovesOnlyTheSelectedAttachment()
    {
        var buffer = new ComposerBuffer();
        buffer.Replace(new ComposerDraft("ab", [new(0, "Image", 1), new(1, "Video", 2)]));

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.RightArrow, false, false, false));
        Assert.Equal(0, buffer.Project(24, 8).CursorRow);
        Assert.Contains("[Video #2]", buffer.Project(24, 8).Lines[0].Plain, StringComparison.Ordinal);
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.Delete, false, false, false));

        Assert.Equal("ab", buffer.Text);
        Assert.Equal(new ComposerAttachment(0, "Image", 1), Assert.Single(buffer.Draft.Attachments));
    }

    [Fact]
    public void Edit_KeepsInsertionOffsetsWhenTextMovesOrIsDeleted()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("a");
        buffer.InsertAttachment("Document", 1);
        buffer.Insert("b");
        buffer.InsertAttachment("Audio", 2);
        buffer.Insert("c");

        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.Home, false, false, false));
        buffer.Insert("start ");
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.End, false, false, false));
        buffer.Handle(new ConsoleKeyInfo('\x15', ConsoleKey.U, false, false, true));

        Assert.Equal(string.Empty, buffer.Text);
        Assert.Equal(new[] { 0, 0 }, buffer.Draft.Attachments.Select(attachment => attachment.Offset));
        Assert.Equal(new[] { "Document", "Audio" }, buffer.Draft.Attachments.Select(attachment => attachment.Kind));
        Assert.False(buffer.IsEmpty);
    }

    [Fact]
    public void Handle_HistoryNavigationRestoresTheAttachmentDraft()
    {
        var buffer = new ComposerBuffer();
        buffer.SeedHistory(["older"]);
        buffer.InsertAttachment("Image", 1);

        buffer.Handle(new ConsoleKeyInfo('\x10', ConsoleKey.P, false, false, true));
        Assert.Equal("older", buffer.Text);
        Assert.Empty(buffer.Draft.Attachments);
        buffer.Handle(new ConsoleKeyInfo('\x0e', ConsoleKey.N, false, false, true));

        Assert.Equal(new ComposerAttachment(0, "Image", 1), Assert.Single(buffer.Draft.Attachments));
    }

    [Fact]
    public void Handle_HistoryRecall_CtrlP_CtrlN()
    {
        var buffer = new ComposerBuffer();
        buffer.Insert("first prompt");
        buffer.RememberAndClearText();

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
        buffer.RememberAndClearText();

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
    public void ForgetAttachments_KeepsLiteralTextAndHistory()
    {
        var buffer = new ComposerBuffer();
        buffer.SeedHistory(["[Image #1]"]);
        buffer.Insert("draft");
        buffer.InsertAttachment("Image", 1);

        buffer.ForgetAttachments();

        Assert.Equal("draft", buffer.Text);
        Assert.Empty(buffer.Draft.Attachments);
        buffer.Handle(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));
        Assert.Equal("[Image #1]", buffer.Text);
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

        Assert.Equal("a\tb", buffer.Draft.Text);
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
