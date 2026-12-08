using CrystalCode.Engine.Tools.Web;

namespace CrystalCode.Searching;

/// <summary>
/// Registers this assembly's web search backends with the host.
/// </summary>
public static class SearchingHost
{
    public static void Register() => WebBackendRegistry.Register(SearchBackends.Create());
}
