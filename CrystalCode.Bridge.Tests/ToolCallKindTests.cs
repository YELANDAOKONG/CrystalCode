using Crystal.Tools;

using CrystalCode.Bridge.Wire;
using CrystalCode.Engine.Tools.Web;

using Xunit;

namespace CrystalCode.Bridge.Tests;

public sealed class ToolCallKindTests
{
    [Theory]
    [InlineData(WebSearchTool.ToolName, "search")]
    [InlineData(WebFetchTool.ToolName, "fetch")]
    public void Kind_MapsTheWebToolsToAcpKinds(string tool, string expected)
    {
        var call = new ToolCall("1", tool, "{}", ToolInputKind.Json);

        Assert.Equal(expected, ToolCallWire.Kind(call));
    }
}
