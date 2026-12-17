using CrystalCode.Display.Paint;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class ModelsWidgetTests
{
    [Fact]
    public void Catalog_WrapsLiteralNamesAndMarksOnlyTheCurrentSelection()
    {
        const string name = "[red]abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz";
        var current = new ModelSelection(new ProviderName("first"), name);
        var report = new ModelsReported([current, new(new ProviderName("second"), name)], current, "fallback");
        var lines = WidgetPaint.Lines(ModelsWidget.Create(report), 40);
        Assert.All(lines, line => Assert.True(TextWidth.Measure(line.Plain) <= 40));
        var text = string.Concat(lines.Select(line => line.Plain.Trim(' ', '│')));
        Assert.Contains(name, text);
        Assert.Contains("second", text);
        Assert.Equal(2, text.Split("(current)").Length);
    }
}
