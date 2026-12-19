using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Plugins;

/// <summary>
/// Tools, client factories, classifiers, slash commands, authentication
/// integrations, and web search backends from one plugin.
/// </summary>
public sealed record PluginContribution
{
    public PluginContribution(
        IEnumerable<IToolContribution>? tools = null,
        IEnumerable<IChatClientFactory>? clients = null,
        IEnumerable<IApprovalClassifier>? classifiers = null,
        IEnumerable<ISlashCommand>? commands = null,
        IEnumerable<IAuthenticationIntegration>? integrations = null,
        IEnumerable<IWebSearchBackend>? searchBackends = null)
    {
        Tools = [.. tools ?? []];
        Clients = [.. clients ?? []];
        Classifiers = [.. classifiers ?? []];
        Commands = [.. commands ?? []];
        Integrations = [.. integrations ?? []];
        SearchBackends = [.. searchBackends ?? []];
    }

    public IReadOnlyList<ITokenEstimator> TokenEstimators { get; init; } = [];

    public IReadOnlyList<IAuthenticationIntegration> Integrations { get; }

    public IReadOnlyList<IWebSearchBackend> SearchBackends { get; }

    public IReadOnlyList<IToolContribution> Tools { get; }

    public IReadOnlyList<IChatClientFactory> Clients { get; }

    public IReadOnlyList<IApprovalClassifier> Classifiers { get; }

    public IReadOnlyList<ISlashCommand> Commands { get; }

    public override string ToString() => nameof(PluginContribution);
}
