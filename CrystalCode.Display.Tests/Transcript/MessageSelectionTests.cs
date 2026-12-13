using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using Xunit;

namespace CrystalCode.Display.Tests.Transcript;

public sealed class MessageSelectionTests
{
    [Fact]
    public void WrappedTable_ExcludesUnselectedColumnFragments()
    {
        const string source = "| A | B |\n| --- | --- |\n| abcdefghijklmnop | 1234567890123456 |";
        var rows = MarkdownRenderer.Render(source, 20);
        var selection = Create(source, 20);
        var first = rows[2].Plain.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, first.Length);
        selection.Drag(selection.Hit(2, 2), selection.Hit(2, 19));
        Assert.Equal(string.Join('\n', first), selection.Copy());
        selection.Drag(selection.Hit(2, 2), selection.Hit(3, 19));
        Assert.Equal("abcdefghijklmnop | 1234567890123456", selection.Copy());
    }

    [Fact]
    public void Table_EscapedPipeKeepsRawMarkdown()
    {
        const string source = "| A | B |\n| --- | --- |\n| **a\\|b** | value |";
        var selection = Create(source, 50);
        selection.Drag(selection.Hit(2, 2), selection.Hit(2, 4));
        Assert.Equal("**a\\|b**", selection.Copy());
    }

    [Fact]
    public void Code_WithBadgeIncludesFencesAndPreservesTabs()
    {
        const string source = "intro\n```cs\n\tvar a = 1;\n```\nend";
        var selection = Create(source, 50);
        selection.Drag(selection.Hit(1, 7), selection.Hit(2, 19));
        Assert.Equal("```cs\n\tvar a = 1;\n```", selection.Copy());
    }

    private static MessageSelection Create(string source, int width)
    {
        var entry = new TranscriptEntry(TranscriptKind.Assistant, source) { Markdown = source };
        return new MessageSelection(new MessageTarget(entry, 0, MarkdownRenderer.Render(source, width).Count), width);
    }
}
