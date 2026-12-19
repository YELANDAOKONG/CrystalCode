using System.Collections.ObjectModel;

using Crystal.Chat;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Questions.Interfaces;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Plugins;

/// <summary>
/// In-process table of plugin contributions. Does not load assemblies from disk.
/// </summary>
public sealed class PluginRegistry
{
    private readonly Dictionary<EstimatorSelection, ITokenEstimator> _estimators = [];

    internal IReadOnlyDictionary<EstimatorSelection, ITokenEstimator> Estimators => _estimators;

    private readonly List<IToolContribution> _tools = [];
    private readonly Dictionary<string, IToolContribution> _replacements = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, IToolContribution> _replacementView;
    private readonly List<IChatClientFactory> _clients = [];
    private readonly List<IAuthenticationIntegration> _integrations = [];
    private readonly List<IWebSearchBackend> _searchBackends = [];
    private readonly List<IApprovalClassifier> _classifiers = [];
    private readonly List<ISlashCommand> _commands = [];
    private readonly HashSet<string> _toolNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _commandNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pluginNames = new(StringComparer.OrdinalIgnoreCase);

    public PluginRegistry()
    {
        _replacementView = new ReadOnlyDictionary<string, IToolContribution>(_replacements);
    }

    /// <summary>
    /// Gets the contributions that append new tool names, in registration order.
    /// </summary>
    public IReadOnlyList<IToolContribution> Tools => _tools;

    /// <summary>
    /// Gets explicit built-in replacements keyed by the reserved tool name.
    /// </summary>
    public IReadOnlyDictionary<string, IToolContribution> Replacements => _replacementView;

    public IReadOnlyList<IChatClientFactory> Clients => _clients;

    /// <summary>
    /// Gets the registered authentication integrations.
    /// </summary>
    public IReadOnlyList<IAuthenticationIntegration> Integrations => _integrations;

    /// <summary>
    /// Gets search backends contributed by in-process plugins.
    /// </summary>
    public IReadOnlyList<IWebSearchBackend> SearchBackends => _searchBackends;

    public IAuthenticationIntegration? FindIntegration(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _integrations.FirstOrDefault(
            integration => string.Equals(integration.Id, id.Trim(), StringComparison.Ordinal));
    }

    public IReadOnlyList<IApprovalClassifier> Classifiers => _classifiers;

    public IReadOnlyList<ISlashCommand> Commands => _commands;

    public static PluginRegistry CreateBuiltIn()
    {
        var registry = new PluginRegistry();
        registry.Add(new WorkspaceToolsPlugin());
        foreach (var plugin in HostDefaults.CreatePlugins())
        {
            registry.Add(plugin);
        }

        return registry;
    }

    public void Add(IPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (string.IsNullOrWhiteSpace(plugin.Name))
        {
            throw new ArgumentException("Plugin name is required.", nameof(plugin));
        }

        var name = plugin.Name.Trim();
        if (!_pluginNames.Add(name))
        {
            throw new InvalidOperationException(
                $"Plugin '{name}' is already registered.");
        }

        var contribution = plugin.Contribute();
        ArgumentNullException.ThrowIfNull(contribution);
        foreach (var tool in contribution.Tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            if (tool.Kind == ToolContributionKind.Replace)
            {
                AddReplacement(name, tool);
                continue;
            }

            if (tool.Kind != ToolContributionKind.Append)
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' contributed tool '{tool.Name}' with an unsupported contribution kind.");
            }

            if (!_toolNames.Add(tool.Name))
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' contributed a duplicate tool '{tool.Name}'.");
            }

            _tools.Add(tool);
        }

        foreach (var estimator in contribution.TokenEstimators)
        {
            var selection = new EstimatorSelection("plugin", estimator.Name, name).Validate();
            if (!_estimators.TryAdd(selection, estimator))
            {
                throw new InvalidOperationException($"Plugin '{name}' contributed a duplicate token estimator.");
            }
        }

        foreach (var client in contribution.Clients)
        {
            ArgumentNullException.ThrowIfNull(client);
            _clients.Add(client);
        }

        foreach (var integration in contribution.Integrations)
        {
            ArgumentNullException.ThrowIfNull(integration);
            if (string.IsNullOrWhiteSpace(integration.Id)
                || FindIntegration(integration.Id) is not null)
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' contributed a duplicate or empty integration id '{integration.Id}'.");
            }

            _integrations.Add(integration);
        }

        foreach (var backend in contribution.SearchBackends)
        {
            ArgumentNullException.ThrowIfNull(backend);
            if (!WebToolSettings.IsValidName(backend.Name)
                || backend.Name != backend.Name.ToLowerInvariant()
                || _searchBackends.Any(existing => existing.Name == backend.Name))
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' contributed a duplicate or invalid web search backend '{backend.Name}'.");
            }

            _searchBackends.Add(backend);
        }

        foreach (var classifier in contribution.Classifiers)
        {
            ArgumentNullException.ThrowIfNull(classifier);
            _classifiers.Add(classifier);
        }

        foreach (var command in contribution.Commands)
        {
            ArgumentNullException.ThrowIfNull(command);
            if (string.IsNullOrWhiteSpace(command.Name)
                || !_commandNames.Add(command.Name.Trim()))
            {
                throw new InvalidOperationException(
                    $"Plugin '{name}' contributed a duplicate command '{command.Name}'.");
            }

            _commands.Add(command);
        }
    }

    public IReadOnlyList<ITool> CreateTools(
        Workspace workspace,
        TodoList todos,
        IUserPrompt prompt,
        HostToolCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(prompt);
        if (!Enum.IsDefined(catalog))
        {
            throw new ArgumentOutOfRangeException(nameof(catalog));
        }

        var tools = new List<ITool>();
        foreach (var contribution in _tools)
        {
            var selected = SelectContribution(contribution, catalog);
            if (!selected.Catalogs.Contains(catalog))
            {
                continue;
            }

            tools.Add(ValidateTool(selected, selected.Create(workspace, todos, prompt)));
        }

        return tools;
    }

    private void AddReplacement(string pluginName, IToolContribution contribution)
    {
        var target = contribution.ReplacementTarget;
        if (string.IsNullOrWhiteSpace(target)
            || !string.Equals(target, contribution.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Plugin '{pluginName}' contributed replacement '{contribution.Name}' without a matching target.");
        }

        if (!ExternalToolNames.IsReserved(target) || !_toolNames.Contains(target))
        {
            throw new InvalidOperationException(
                $"Plugin '{pluginName}' cannot replace unknown built-in tool '{target}'.");
        }

        if (!_replacements.TryAdd(target, contribution))
        {
            throw new InvalidOperationException(
                $"Built-in tool '{target}' already has a replacement.");
        }
    }

    private IToolContribution SelectContribution(
        IToolContribution contribution,
        HostToolCatalog catalog)
    {
        if (_replacements.TryGetValue(contribution.Name, out var replacement)
            && replacement.Catalogs.Contains(catalog))
        {
            return replacement;
        }

        return contribution;
    }

    private static ITool ValidateTool(
        IToolContribution contribution,
        ITool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (!string.Equals(tool.Definition.Name, contribution.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Tool contribution '{contribution.Name}' returned definition '{tool.Definition.Name}'.");
        }

        return tool;
    }

    public IReadOnlyList<IMultimodalTool> CreateMultimodalTools(
        Workspace workspace,
        TodoList todos,
        IUserPrompt prompt,
        HostToolCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(prompt);
        if (!Enum.IsDefined(catalog))
        {
            throw new ArgumentOutOfRangeException(nameof(catalog));
        }

        var tools = new List<IMultimodalTool>();
        foreach (var contribution in _tools)
        {
            var selected = SelectContribution(contribution, catalog);
            if (!selected.Catalogs.Contains(catalog))
            {
                continue;
            }

            var tool = selected.CreateMultimodal(workspace, todos, prompt);
            if (tool is not null)
            {
                if (!string.Equals(
                        tool.Definition.Name,
                        selected.Name,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Multimodal tool '{tool.Definition.Name}' must match contribution '{selected.Name}'.");
                }

                tools.Add(tool);
            }
        }

        return tools;
    }

    public IStreamingChatClient CreateClient(HarnessSettings settings, string apiKey) =>
        CreateClient(settings, new ProviderCredential(apiKey));

    public IStreamingChatClient CreateClient(HarnessSettings settings, ProviderCredential credential) =>
        CreateClient(settings, credential, null);

    internal IStreamingChatClient CreateClient(
        HarnessSettings settings,
        ProviderCredential credential,
        Func<ProviderRequestContext>? requestContext)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.ActiveProvider.RequiresApiKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(credential.ApiKey);
        }
        var protocol = settings.ActiveProvider.Protocol;
        foreach (var factory in _clients)
        {
            if (factory.CanCreate(protocol))
            {
                return requestContext is null
                    ? factory.Create(settings, credential)
                    : factory.Create(settings, credential, requestContext);
            }
        }

        throw new NotSupportedException(
            $"Provider protocol '{protocol.Value}' is not supported.");
    }

    public IStreamingMultimodalChatClient? CreateMultimodalClient(
        HarnessSettings settings,
        string apiKey) =>
        CreateMultimodalClient(settings, new ProviderCredential(apiKey));

    public IStreamingMultimodalChatClient? CreateMultimodalClient(
        HarnessSettings settings,
        ProviderCredential credential) =>
        CreateMultimodalClient(settings, credential, null);

    internal IStreamingMultimodalChatClient? CreateMultimodalClient(
        HarnessSettings settings,
        ProviderCredential credential,
        Func<ProviderRequestContext>? requestContext,
        MultimodalFileRequests? fileRequests = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        if (settings.ActiveProvider.RequiresApiKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(credential.ApiKey);
        }
        if (!ResourceKinds.All.Any(kind => ResourceKinds.Accepts(settings.ActiveModel, kind)))
        {
            return null;
        }

        var protocol = settings.ActiveProvider.Protocol;
        foreach (var factory in _clients)
        {
            if (factory.CanCreate(protocol))
            {
                if (requestContext is null)
                {
                    return factory.CreateMultimodal(settings, credential);
                }

                return fileRequests is null
                    ? factory.CreateMultimodal(settings, credential, requestContext)
                    : factory.CreateMultimodal(settings, credential, requestContext, fileRequests);
            }
        }

        return null;
    }

    public ISlashCommand? FindCommand(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var key = name.Trim();
        foreach (var command in _commands)
        {
            if (string.Equals(command.Name, key, StringComparison.OrdinalIgnoreCase))
            {
                return command;
            }
        }

        return null;
    }

    public bool TryExecute(string raw, ISlashOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed[0] != '/')
        {
            return false;
        }

        var body = trimmed[1..];
        var space = body.IndexOf(' ');
        var name = space < 0 ? body : body[..space];
        var argument = space < 0 ? string.Empty : body[(space + 1)..].Trim();
        var command = FindCommand(name);
        if (command is null)
        {
            return false;
        }

        command.Execute(argument, output);
        return true;
    }
}
