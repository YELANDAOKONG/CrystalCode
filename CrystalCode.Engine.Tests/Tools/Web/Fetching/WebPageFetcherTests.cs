using Xunit;

using System.Net;

using CrystalCode.Engine.Tools.Web;
using CrystalCode.Engine.Tools.Web.Fetching;

namespace CrystalCode.Engine.Tests.Tools.Web.Fetching;

public sealed class WebPageFetcherTests
{
    [Fact]
    public async Task ConvertsHtmlToMarkdownByDefault()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Html("<h1>Title</h1><p>Body</p>"));

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal("# Title\n\nBody", text);
    }

    [Fact]
    public async Task ExtractsPlainText()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Html("<h1>Title</h1><p>Body</p>"));

        var text = await FetchAsync(
            handler,
            """{"url":"https://example.com/","format":"text"}""");

        Assert.Equal("TitleBody", text);
    }

    [Fact]
    public async Task ReturnsRawHtml()
    {
        const string page = "<h1>Title</h1><p>Body</p>";
        var handler = new FakeHttpMessageHandler().Respond(_ => TestResponses.Html(page));

        var text = await FetchAsync(
            handler,
            """{"url":"https://example.com/","format":"html"}""");

        Assert.Equal(page, text);
    }

    [Fact]
    public async Task ReturnsTheBodyWhenTheContentTypeIsNotHtml()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => TestResponses.Text("plain body"));

        var text = await FetchAsync(
            handler,
            """{"url":"https://example.com/","format":"markdown"}""");

        Assert.Equal("plain body", text);
    }

    [Fact]
    public async Task RejectsImageContent()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Text("binary", "image/png"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Equal("Unsupported fetched image content type: image/png.", exception.Message);
    }

    [Fact]
    public async Task RejectsFileContent()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Text("binary", "application/pdf"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Equal("Unsupported fetched file content type: application/pdf.", exception.Message);
    }

    [Fact]
    public async Task AllowsSvgContent()
    {
        const string svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>";
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Text(svg, "image/svg+xml"));

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal(svg, text);
    }

    [Fact]
    public async Task RetriesACloudflareChallenge()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => TestResponses.CloudflareChallenge())
            .Respond(_ => TestResponses.Html("<p>ok</p>"));

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal("ok", text);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("CrystalCode", handler.Requests[0].Header("User-Agent"), StringComparison.Ordinal);
        Assert.Equal("CrystalCode", handler.Requests[1].Header("User-Agent"));
        Assert.DoesNotContain("opencode", handler.Requests[0].Header("User-Agent"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReportsAnHttpStatusFailure()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Status(HttpStatusCode.NotFound));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Equal("Page fetch failed with HTTP status 404.", exception.Message);
    }

    [Fact]
    public async Task ReportsANetworkFailure()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => throw new HttpRequestException("boom"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Equal("Network request failed or timed out.", exception.Message);
    }

    [Fact]
    public async Task TruncatesLongText()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Html("<p>abcdefghijklmnopqrstuvwxyz</p>"));

        var text = await FetchAsync(
            handler,
            """{"url":"https://example.com/","maxCharacters":10}""");

        Assert.Equal("abcdefghij\n[truncated to 10 characters]", text);
    }

    [Fact]
    public async Task SendsTheFormatAcceptHeader()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => TestResponses.Html("<p>x</p>"));

        await FetchAsync(handler, """{"url":"https://example.com/","format":"markdown"}""");

        Assert.Contains("text/markdown", handler.Requests[0].Header("Accept"), StringComparison.Ordinal);
    }

    // Hosts named here count as private; every other host is public. No test resolves a name.
    private static async Task<string> FetchAsync(
        FakeHttpMessageHandler handler,
        string argumentsJson,
        params string[] privateHosts)
    {
        Assert.True(FetchArguments.TryRead(argumentsJson, out var request, out var error), error);
        using var http = new HttpClient(handler);
        return await WebPageFetcher.FetchAsync(
            http,
            request,
            (url, _) => Task.FromResult(!privateHosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase)),
            CancellationToken.None);
    }

    private static HttpResponseMessage Redirect(string location, HttpStatusCode status = HttpStatusCode.Found)
    {
        var response = TestResponses.Status(status);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    [Fact]
    public async Task RefusesAPrivateHost()
    {
        var handler = new FakeHttpMessageHandler();

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"http://intranet.local/admin"}""", "intranet.local"));

        Assert.Equal(WebAddressPolicy.RefusalText, exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task FollowsAPublicRedirect()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("https://www.example.com/next"))
            .Respond(_ => TestResponses.Html("<p>arrived</p>"));

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal("arrived", text);
        Assert.Equal("https://www.example.com/next", handler.Requests[1].Uri!.ToString());
    }

    [Fact]
    public async Task FollowsARelativeRedirect()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("/moved", HttpStatusCode.MovedPermanently))
            .Respond(_ => TestResponses.Html("<p>ok</p>"));

        await FetchAsync(handler, """{"url":"https://example.com/old"}""");

        Assert.Equal("https://example.com/moved", handler.Requests[1].Uri!.ToString());
    }

    [Fact]
    public async Task RefusesARedirectToAPrivateHost()
    {
        var handler = new FakeHttpMessageHandler()
            .Respond(_ => Redirect("http://169.254.169.254/latest/meta-data/"))
            .Respond(_ => TestResponses.Text("secret"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}""", "169.254.169.254"));

        Assert.Equal(WebAddressPolicy.RefusalText, exception.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task RefusesARedirectToANonHttpScheme()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect("file:///etc/passwd"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Contains("not http or https", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusesARedirectThatCarriesCredentials()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ => Redirect("https://user:pass@example.org/"));

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Contains("credentials", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopsAfterTooManyRedirects()
    {
        var handler = new FakeHttpMessageHandler();
        for (var count = 0; count < 10; count++)
        {
            handler.Respond(_ => Redirect("https://example.com/again"));
        }

        var exception = await Assert.ThrowsAsync<WebToolException>(
            () => FetchAsync(handler, """{"url":"https://example.com/"}"""));

        Assert.Contains("redirected more than", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecodesTheCharsetTheResponseNames()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk = System.Text.Encoding.GetEncoding("gbk");
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(gbk.GetBytes("<p>你好</p>"))
            };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html")
            {
                CharSet = "gbk"
            };
            return response;
        });

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal("你好", text);
    }

    [Fact]
    public async Task FallsBackToUtf8ForAnUnknownCharset()
    {
        var handler = new FakeHttpMessageHandler().Respond(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("<p>caf\u00e9</p>"))
            };
            response.Content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=x-unknown");
            return response;
        });

        var text = await FetchAsync(handler, """{"url":"https://example.com/"}""");

        Assert.Equal("caf\u00e9", text);
    }
}
