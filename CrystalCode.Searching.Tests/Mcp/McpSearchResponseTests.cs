using CrystalCode.Plugins.Search;
using CrystalCode.Searching.Mcp;

namespace CrystalCode.Searching.Tests.Mcp;

public sealed class McpSearchResponseTests
{
    [Fact]
    public void ReadsAPlainJsonBody()
    {
        var body = """
            {"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"hello"}]}}
            """;

        Assert.Equal("hello", McpSearchResponse.Read(body));
    }

    [Fact]
    public void ReadsAnEventStreamBody()
    {
        var body = """
            event: message
            data: {"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"hello"}]}}
            """;

        Assert.Equal("hello", McpSearchResponse.Read(body));
    }

    [Fact]
    public void JoinsMultipleTextItems()
    {
        var body = """
            {"result":{"content":[{"type":"text","text":"one"},{"type":"image","data":"x"},{"type":"text","text":"two"}]}}
            """;

        Assert.Equal("one\ntwo", McpSearchResponse.Read(body));
    }

    [Fact]
    public void ReadsAProtocolError()
    {
        var body = """{"error":{"code":-32000,"message":"boom"}}""";

        var error = Assert.Throws<PluginSearchException>(() => McpSearchResponse.Read(body));

        Assert.Equal("The search provider returned an error.", error.Message);
        Assert.False(error.CanFallBack);
    }

    [Fact]
    public void ReadsAResultError()
    {
        var body = """
            {"result":{"isError":true,"content":[{"type":"text","text":"rate limited"}]}}
            """;

        var error = Assert.Throws<PluginSearchException>(() => McpSearchResponse.Read(body));

        Assert.Equal("The search provider returned an error.", error.Message);
        Assert.False(error.CanFallBack);
    }

    [Fact]
    public void ReadsAnEmptyResult()
    {
        Assert.Empty(McpSearchResponse.Read("""{"result":{"content":[]}}"""));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"result":{"content":null}}""")]
    public void RejectsAnInvalidResponse(string body)
    {
        var error = Assert.Throws<PluginSearchException>(() => McpSearchResponse.Read(body));

        Assert.Equal("The search provider returned an invalid MCP response.", error.Message);
        Assert.False(error.CanFallBack);
    }
}
