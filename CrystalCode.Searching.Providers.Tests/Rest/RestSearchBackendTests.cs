using CrystalCode.Searching;

namespace CrystalCode.Searching.Providers.Tests.Rest;

public sealed class RestSearchBackendTests
{
    [Theory]
    [InlineData("tavily", """{"results":[]}""")]
    [InlineData("bocha", """{"code":200,"data":{"webPages":{"value":[]}}}""")]
    [InlineData("perplexity", """{"results":[]}""")]
    [InlineData("firecrawl", """{"success":true,"data":{"web":[]}}""")]
    public async Task ReturnsEmptyTextForNoResults(string providerName, string body)
    {
        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), providerName);
        Assert.Equal(string.Empty, text);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    public async Task RejectsBodiesThatAreNotJsonObjects(string body)
    {
        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, "tavily"));

        Assert.Equal("The search provider returned an invalid JSON response.", failure.Message);
        Assert.True(failure.CanFallBack);
    }

    [Theory]
    [InlineData("tavily", """{"results":{}}""")]
    [InlineData("tavily", """{}""")]
    [InlineData("bocha", """{"code":200,"data":{"webPages":{"value":null}}}""")]
    [InlineData("bocha", """{"code":200,"data":{}}""")]
    [InlineData("perplexity", """{"results":"invalid"}""")]
    [InlineData("perplexity", """{}""")]
    [InlineData("firecrawl", """{"success":true,"data":{"web":{}}}""")]
    [InlineData("firecrawl", """{"success":true,"data":{}}""")]
    public async Task SearchAsync_MissingOrMalformedResultArray_AllowsFallback(string providerName, string body)
    {
        var handler = new FakeHttpMessageHandler().Respond(body);

        var failure = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, providerName));

        Assert.Equal("The search provider returned an invalid results array.", failure.Message);
        Assert.True(failure.CanFallBack);
    }

    [Theory]
    [InlineData("tavily", """{"results":[null,42,"text",{}]}""")]
    [InlineData("bocha", """{"data":{"webPages":{"value":[null]}}}""")]
    [InlineData("perplexity", """{"results":[null]}""")]
    [InlineData("firecrawl", """{"data":{"web":[null]}}""")]
    public async Task SkipsInvalidItems(string provider, string body)
    {
        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), provider);

        Assert.Empty(text);
    }
}
