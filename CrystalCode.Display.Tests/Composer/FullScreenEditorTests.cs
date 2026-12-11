using CrystalCode.Display.Composer;
using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;

using Xunit;

namespace CrystalCode.Display.Tests.Composer;

public sealed class FullScreenEditorTests
{
    [Fact]
    public void Enter_InsertsANewlineAndF8Applies()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal("ab"), planMode: false, customMode: null);

        editor.Handle(Key(ConsoleKey.Enter, '\r'));
        editor.Handle(Key(ConsoleKey.C, 'c'));
        editor.Handle(Key(ConsoleKey.F8, '\0'));

        Assert.True(editor.Closed);
        Assert.True(editor.Applied);
        Assert.Equal("ab\nc", editor.Draft.Text);
    }

    [Fact]
    public void CtrlS_Applies()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal("x"), planMode: false, customMode: null);

        editor.Handle(new InputKey(ConsoleKey.S, '\u0013', ConsoleModifiers.Control));

        Assert.True(editor.Applied);
    }

    [Fact]
    public void Escape_CancelsWithoutApplying()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal("x"), planMode: false, customMode: null);

        editor.Handle(Key(ConsoleKey.Escape, '\u001b'));

        Assert.True(editor.Closed);
        Assert.False(editor.Applied);
    }

    [Fact]
    public void QuestionMarkAndTab_AreText()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal(string.Empty), planMode: false, customMode: null);

        editor.Handle(Key(ConsoleKey.Oem2, '?'));
        editor.Handle(Key(ConsoleKey.Tab, '\t'));
        editor.Handle(Key(ConsoleKey.F8, '\0'));

        Assert.Equal("?\t", editor.Draft.Text);
    }

    [Fact]
    public void AttachmentRow_SurvivesAnEditorRoundTrip()
    {
        var submitted = new ComposerDraft("ab", [new(1, "Image", 3)]);
        var editor = new FullScreenEditor(submitted, planMode: false, customMode: null);

        var view = editor.Paint(50, 8);

        Assert.Contains("[Image #3]", view.Lines[1].Plain, StringComparison.Ordinal);
        Assert.StartsWith("│ ab", view.Lines[2].Plain);
        Assert.Equal(submitted.Text, editor.Draft.Text);
        Assert.Equal(submitted.Attachments, editor.Draft.Attachments.AsEnumerable());
    }

    [Fact]
    public void Paint_FillsTheScreenAndPlacesTheCursorBelowTheHeader()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal("hello"), planMode: false, customMode: null);

        var view = editor.Paint(40, 10);

        Assert.Equal(10, view.Lines.Count);
        Assert.Equal(1, view.CursorRow);
        Assert.Contains("Line 1/1", view.Lines[0].Plain);
    }

    [Fact]
    public void Paint_ShowsTheTextWithoutTheModePrompt()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal("hello"), planMode: false, customMode: null);

        var view = editor.Paint(40, 10);

        Assert.StartsWith("\u2502 hello ", view.Lines[1].Plain);
        Assert.Equal(7, view.CursorColumn);
    }

    [Fact]
    public void Paint_DrawsAThumbInsideTheBorderOnlyWhenTheTextScrolls()
    {
        var long_ = new FullScreenEditor(
            ComposerDraft.Literal(string.Join('\n', Enumerable.Range(1, 40).Select(number => "line " + number))),
            planMode: false,
            customMode: null);
        var short_ = new FullScreenEditor(ComposerDraft.Literal("one\ntwo"), planMode: false, customMode: null);

        var scrolled = long_.Paint(30, 8);
        var fits = short_.Paint(30, 8);

        Assert.Contains(scrolled.Lines, line => line.Plain.EndsWith("\u2502 \u2503", StringComparison.Ordinal));
        Assert.All(scrolled.Lines.Skip(1).SkipLast(1), line => Assert.Equal('\u2502', line.Plain[^3]));
        Assert.All(scrolled.Lines, line => Assert.Equal(30, TextWidth.Measure(line.Plain)));
        Assert.DoesNotContain(fits.Lines, line => line.Plain.Contains('\u2503', StringComparison.Ordinal));
        Assert.All(fits.Lines, line => Assert.Equal(30, TextWidth.Measure(line.Plain)));
    }

    [Fact]
    public void Paint_KeepsWideCharactersWithinTheFrameAndPlacesTheCursorAfterThem()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal(string.Empty), planMode: false, customMode: null);

        editor.Handle(new InputPaste("\u80fd\u597dh"));
        var view = editor.Paint(40, 8);

        Assert.All(view.Lines, line => Assert.Equal(40, TextWidth.Measure(line.Plain)));
        Assert.Contains("\u80fd\u597dh", view.Lines[1].Plain, StringComparison.Ordinal);
        // Border and gap, then two wide characters (4 cells) and one narrow one.
        Assert.Equal(2 + 4 + 1, view.CursorColumn);
        Assert.Equal(1, view.CursorRow);
    }

    [Fact]
    public void Paint_KeepsTheBorderIntactWhileTheTextScrolls()
    {
        var text = string.Join('\n', Enumerable.Range(1, 40).Select(number => "line " + number + " \u4e2d\u6587"));
        var editor = new FullScreenEditor(ComposerDraft.Literal(text), planMode: false, customMode: null);

        var view = editor.Paint(30, 8);

        Assert.Equal(8, view.Lines.Count);
        Assert.StartsWith("\u256d", view.Lines[0].Plain);
        Assert.StartsWith("\u2570", view.Lines[7].Plain);
        for (var row = 0; row < view.Lines.Count; row++)
        {
            Assert.Equal(30, TextWidth.Measure(view.Lines[row].Plain));
        }

        for (var row = 1; row < 7; row++)
        {
            Assert.StartsWith("\u2502", view.Lines[row].Plain);
            Assert.Equal('\u2502', view.Lines[row].Plain[^3]);
        }

        Assert.Contains("line 40", view.Lines[6].Plain);
        Assert.InRange(view.CursorRow, 1, 6);
    }

    [Fact]
    public void Paint_WrapsLongLinesInsideTheBorder()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal(new string('x', 100)), planMode: false, customMode: null);

        var view = editor.Paint(24, 8);

        foreach (var line in view.Lines)
        {
            Assert.Equal(24, TextWidth.Measure(line.Plain));
        }

        Assert.InRange(view.CursorColumn, 2, 22);
    }

    [Fact]
    public void Wheel_ScrollsTheTextAndKeepsTheBorder()
    {
        var text = string.Join('\n', Enumerable.Range(1, 60).Select(number => "line " + number));
        var editor = new FullScreenEditor(ComposerDraft.Literal(text), planMode: false, customMode: null);
        editor.Paint(30, 8);

        editor.Handle(new InputWheel(30));
        var view = editor.Paint(30, 8);

        Assert.DoesNotContain(view.Lines, line => line.Plain.Contains("line 60"));
        Assert.Contains(view.Lines, line => line.Plain.Contains("line 30"));
        Assert.Contains("Line 30/60", view.Lines[0].Plain);
        AssertBordered(view, 30);

        editor.Handle(new InputWheel(-1000));
        view = editor.Paint(30, 8);

        Assert.Contains(view.Lines, line => line.Plain.Contains("line 60"));
        AssertBordered(view, 30);

        editor.Handle(new InputWheel(1000));
        view = editor.Paint(30, 8);

        Assert.Contains(view.Lines, line => line.Plain.Contains("line 1 "));
        AssertBordered(view, 30);
    }

    [Fact]
    public void PageKeys_MoveByOneWindow()
    {
        var text = string.Join('\n', Enumerable.Range(1, 60).Select(number => "line " + number));
        var editor = new FullScreenEditor(ComposerDraft.Literal(text), planMode: false, customMode: null);
        editor.Paint(30, 8);

        editor.Handle(Key(ConsoleKey.PageUp, '\0'));
        var view = editor.Paint(30, 8);

        Assert.Contains("Line 55/60", view.Lines[0].Plain);
        editor.Handle(Key(ConsoleKey.PageDown, '\0'));
        view = editor.Paint(30, 8);
        Assert.Contains("Line 60/60", view.Lines[0].Plain);
        AssertBordered(view, 30);
    }

    private static void AssertBordered(ComposerView view, int width)
    {
        Assert.StartsWith("\u256d", view.Lines[0].Plain);
        Assert.StartsWith("\u2570", view.Lines[^1].Plain);
        foreach (var line in view.Lines)
        {
            Assert.Equal(width, TextWidth.Measure(line.Plain));
        }

        for (var row = 1; row < view.Lines.Count - 1; row++)
        {
            Assert.StartsWith("\u2502", view.Lines[row].Plain);
            Assert.Equal('\u2502', view.Lines[row].Plain[^3]);
        }
    }

    [Fact]
    public void Paste_InsertsText()
    {
        var editor = new FullScreenEditor(ComposerDraft.Literal(string.Empty), planMode: false, customMode: null);

        editor.Handle(new InputPaste("one\ntwo"));

        Assert.Equal("one\ntwo", editor.Draft.Text);
    }

    private static InputKey Key(ConsoleKey key, char ch) =>
        new(key, ch, ConsoleModifiers.None);
}
