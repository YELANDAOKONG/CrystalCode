using CrystalCode.Display.Paint;
using CrystalCode.Display.Transcript;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class TranscriptDisplaySettingsPickerTests
{
    [Fact]
    public void Render_FillsTheFullPageAndShowsSelectedSettingAndFooter()
    {
        var lines = TranscriptDisplaySettingsPicker.Render(
            new TranscriptDisplaySettings(Thinking: AutoFoldMode.KeepLatest),
            selected: 1,
            width: 120,
            height: 36);

        Assert.Equal(36, lines.Count);
        Assert.StartsWith("╭─ Transcript Display", lines[0].Plain);
        Assert.StartsWith("╰", lines[^1].Plain);
        Assert.All(lines.Skip(1).SkipLast(1), line =>
        {
            Assert.StartsWith("│", line.Plain);
            Assert.EndsWith("│", line.Plain);
        });
        Assert.Contains(lines, line => line.Plain.Contains("> Before Thinking  Keep Latest", StringComparison.Ordinal));
        Assert.Contains("Esc Close", lines[^2].Plain);
    }

    [Theory]
    [InlineData(28, 12)]
    [InlineData(40, 20)]
    public void Render_StaysWithinNarrowTerminalBounds(int width, int height)
    {
        var lines = TranscriptDisplaySettingsPicker.Render(
            TranscriptDisplaySettings.Default,
            selected: 0,
            width,
            height);

        Assert.Equal(height, lines.Count);
        Assert.All(lines, line => Assert.True(TextWidth.Measure(line.Plain) <= width));
    }
}
