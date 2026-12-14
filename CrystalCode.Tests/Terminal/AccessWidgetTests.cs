using CrystalCode.Display.Paint;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class AccessWidgetTests
{
    [Fact]
    public void Session_WrapsLiteralPathsWithinCard()
    {
        const string path = "/[red]/abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz/end";
        var listing = new AccessListing(new DirectoryAccess("/work", "read"), [new DirectoryAccess(path, "write")]);
        var lines = WidgetPaint.Lines(AccessWidget.Create(listing), 40);
        Assert.All(lines, line => Assert.True(TextWidth.Measure(line.Plain) <= 40));
        var text = string.Concat(lines.Select(line => line.Plain.Trim(' ', '│')));
        Assert.Contains("Directory access", text);
        Assert.Contains("Read", text);
        Assert.Contains("Write", text);
        Assert.Contains(path, text);
        Assert.Contains("built-in", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Defaults_ShowOnlyStoredRulesOrEmptyState(bool empty)
    {
        var listing = new AccessListing(null, empty ? [] : [new DirectoryAccess("/reference", "read")]);
        var lines = WidgetPaint.Lines(AccessWidget.Create(listing), 72);
        var text = string.Join("\n", lines.Select(line => line.Plain));
        Assert.Contains("Default directories", text);
        Assert.Contains(empty ? AccessListing.EmptyDefaults : "/reference", text);
        Assert.DoesNotContain("Session directories", text);
    }
}
