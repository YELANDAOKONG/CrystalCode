using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;

namespace CrystalCode.Engine.Tests.Tools.Web;

/// <summary>
/// Contributes scripted search backends to one plugin registry.
/// </summary>
internal sealed class FakeWebSearchPlugin(params FakeWebSearchBackend[] backends) : IPlugin
{
    public string Name => "fake-search";

    public PluginContribution Contribute() => new(searchBackends: backends);
}
