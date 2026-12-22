using CrystalCode.Display.Cards;
using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;

using Xunit;

namespace CrystalCode.Display.Tests.Cards;

public sealed class QueueCardTests
{
    [Theory]
    [InlineData("Image")]
    [InlineData("Audio")]
    [InlineData("Video")]
    [InlineData("Document")]
    public void TryCreate_AttachmentHasItsOwnRowAndComposerColor(string kind)
    {
        var attachment = new ComposerAttachment(0, kind, 3);
        var draft = new ComposerDraft("Inspect this", [attachment]);
        var lines = WidgetPaint.Lines(QueueCard.TryCreate([draft], 80)!, 80);
        var body = Assert.Single(lines, line => line.Plain.Contains("Inspect this", StringComparison.Ordinal));
        var media = Assert.Single(lines, line => line.Plain.Contains(attachment.Label, StringComparison.Ordinal));

        Assert.DoesNotContain(attachment.Label, body.Plain, StringComparison.Ordinal);
        Assert.Contains($"[{attachment.Color}]", media.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TryCreate_AttachmentOnlyUsesOneBodyRow()
    {
        var draft = new ComposerDraft(string.Empty, [new ComposerAttachment(0, "Image", 1)]);
        var lines = WidgetPaint.Lines(QueueCard.TryCreate([draft], 80)!, 80);

        Assert.Equal(3, lines.Count);
        Assert.Contains("1.", lines[1].Plain, StringComparison.Ordinal);
        Assert.Contains("[Image #1]", lines[1].Plain, StringComparison.Ordinal);
    }

    [Fact]
    public void TryCreate_TypedLabelRemainsBodyText()
    {
        var lines = WidgetPaint.Lines(QueueCard.TryCreate([ComposerDraft.Literal("[Image #1]")], 80)!, 80);
        var body = Assert.Single(lines, line => line.Plain.Contains("[Image #1]", StringComparison.Ordinal));

        Assert.Contains($"[{Theme.User}]", body.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain($"[{Theme.Image}]", body.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void TryCreate_OverflowShowsRemainingAttachmentCount()
    {
        var draft = new ComposerDraft("Inspect",
            [.. Enumerable.Range(1, 8).Select(number => new ComposerAttachment(0, "Image", number))]);
        var lines = WidgetPaint.Lines(QueueCard.TryCreate([draft], 40)!, 40);
        var media = Assert.Single(lines, line => line.Plain.Contains("[Image #1]", StringComparison.Ordinal));

        Assert.Contains("+6", media.Plain, StringComparison.Ordinal);
        Assert.Equal(4, lines.Count);
    }

    [Fact]
    public void Compact_ReservesColoredCountsBeforeLongBody()
    {
        var image = new ComposerAttachment(0, "Image", 1);
        var document = new ComposerAttachment(0, "Document", 2);
        var draft = new ComposerDraft(new string('x', 200), [image, image with { Number = 3 }, document]);
        var line = Assert.Single(QueueCard.Compact([draft], 48, 1));

        Assert.Contains("Image ×2", line.Plain, StringComparison.Ordinal);
        Assert.Contains("Document ×1", line.Plain, StringComparison.Ordinal);
        Assert.Contains($"[{image.Color}]Image ×2[/]", line.Markup, StringComparison.Ordinal);
        Assert.Contains($"[{document.Color}]Document ×1[/]", line.Markup, StringComparison.Ordinal);
        Assert.True(TextWidth.Measure(line.Plain) <= 48);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(80)]
    public void Compact_RespectsWidthAndRowBudget(int width)
    {
        var draft = new ComposerDraft("查看布局\n[red]literal[/]\ttext",
            [new ComposerAttachment(0, "Image", 1), new ComposerAttachment(0, "Document", 2)]);
        var lines = QueueCard.Compact([draft, draft, draft], width, 2);

        Assert.Equal(2, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.True(TextWidth.Measure(line.Plain) <= width);
            Assert.DoesNotContain('\n', line.Plain);
            Assert.DoesNotContain('\t', line.Plain);
            Assert.Equal(line.Plain, Spectre.Console.Markup.Remove(line.Markup));
        });
        Assert.Empty(QueueCard.Compact([draft], width, 0));
    }

    [Fact]
    public void TryCreate_KeepsItemsUntilSent()
    {
        var lines = WidgetPaint.Plain(QueueCard.TryCreate([ComposerDraft.Literal("first"), ComposerDraft.Literal("second")], 48)!, 48);
        var text = string.Join('\n', lines);

        Assert.Contains("Queued", text, StringComparison.Ordinal);
        Assert.Contains("first", text, StringComparison.Ordinal);
        Assert.Contains("second", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TryCreate_EmptyIsNull()
    {
        Assert.Null(QueueCard.TryCreate([], 48));
    }

    [Fact]
    public void TryCreate_WideCjkItemFitsWidth()
    {
        const int width = 80;
        var lines = WidgetPaint.Lines(QueueCard.TryCreate([ComposerDraft.Literal("查看其他问题")], width)!, width);

        Assert.True(lines.Count >= 3);
        foreach (var line in lines)
        {
            Assert.DoesNotContain('\n', line.Plain);
            Assert.True(TextWidth.Measure(line.Plain) <= width);
        }
    }
}
