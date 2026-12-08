using CrystalCode.Engine.Tools.Web;
using CrystalCode.Engine.Tools.Web.Interfaces;

namespace CrystalCode.Searching;

/// <summary>
/// The search backends this assembly provides, in the order a fresh
/// configuration tries them. The first needs no key.
/// </summary>
public static class SearchBackends
{
    public static IReadOnlyList<IWebSearchBackend> Create() =>
        Create(WebHttp.Shared, Environment.GetEnvironmentVariable);

    internal static IReadOnlyList<IWebSearchBackend> Create(
        HttpClient http,
        Func<string, string?> environment) =>
        [.. SearchProviders.All.Select(definition => new WebSearchBackend(definition, http, environment))];
}
