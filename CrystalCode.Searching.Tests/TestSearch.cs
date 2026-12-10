using CrystalCode.Plugins.Search;

namespace CrystalCode.Searching.Tests;

internal static class TestSearch
{
    public static async Task<string> RunAsync(
        FakeHttpMessageHandler handler,
        string providerName = "parallel",
        PluginSearchRequest? request = null,
        string? apiKey = "test-key",
        Func<string, string?>? environment = null)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var backends = SearchBackends.Create(http, environment ?? TestEnvironment.Empty);
        var backend = backends.Single(backend => backend.Name == providerName);
        return await backend.SearchAsync(request ?? new PluginSearchRequest("crystal", 8, "auto", null),
            apiKey, CancellationToken.None);
    }
}
