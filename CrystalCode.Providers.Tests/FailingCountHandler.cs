namespace CrystalCode.Providers.Tests;

internal sealed class FailingCountHandler(bool timeout) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        timeout
            ? throw new TaskCanceledException("private information")
            : throw new HttpRequestException("private information");
}
