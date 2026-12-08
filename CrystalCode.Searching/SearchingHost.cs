using CrystalCode.Engine.Plugins;

namespace CrystalCode.Searching;

/// <summary>
/// Registers this assembly's web search backends with the host.
/// </summary>
public static class SearchingHost
{
    public const string Key = "searching";

    public static HostContribution CreateContribution() => new(
        Key,
        plugins: [static () => new SearchingPlugin()]);

    public static void Register() => HostDefaults.Register(CreateContribution());
}
