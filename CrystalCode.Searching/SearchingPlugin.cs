using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;

namespace CrystalCode.Searching;

/// <summary>
/// Contributes this assembly's web search backends to the plugin table.
/// </summary>
public sealed class SearchingPlugin : IPlugin
{
    public string Name => "searching";

    public PluginContribution Contribute() => new(searchBackends: SearchBackends.Create());
}
