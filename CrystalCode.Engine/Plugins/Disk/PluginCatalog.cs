using System.Reflection;

using Crystal.Chat;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Notifications;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Plugins.Authentication;
using CrystalCode.Plugins.Authentication.Interfaces;
using CrystalCode.Plugins.Cli;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Clients.Interfaces;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Plugins.Data;
using CrystalCode.Plugins.Data.Interfaces;
using CrystalCode.Plugins.Environment;
using CrystalCode.Plugins.Environment.Interfaces;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;
using CrystalCode.Plugins.Interfaces;
using CrystalCode.Plugins.Models;
using CrystalCode.Plugins.Models.Interfaces;
using CrystalCode.Plugins.Tools;
using CrystalCode.Plugins.Tools.Interfaces;
using CrystalCode.Searching.Interfaces;
using CrystalCode.Tools;
using CrystalCode.Tools.Interfaces;

using DiskContribution = CrystalCode.Plugins.PluginContribution;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>
/// Plugins loaded from <c>~/.crystal/plugins</c> and the workspace
/// <c>.crystal/plugins</c> tree.
/// </summary>
public sealed class PluginCatalog
{
    private static readonly string[] BuiltInProtocols =
    [
        "deepseek",
        "openai",
        "responses",
        "anthropic",
        "gemini",
        "ollama"
    ];

    private readonly List<IPluginClientFactory> _clients;
    private readonly List<IPluginClientFactory> _overrides;
    private readonly IReadOnlyList<LoadedPlugin> _instances;

    internal IReadOnlyDictionary<EstimatorSelection, ITokenEstimator> Estimators { get; private init; } =
        new Dictionary<EstimatorSelection, ITokenEstimator>();

    internal object? EstimatorFactory(string protocol, Func<object?> builtIn) =>
        (object?)_overrides.FirstOrDefault(factory => factory.CanCreate(protocol))
        ?? builtIn() ?? _clients.FirstOrDefault(factory => factory.CanCreate(protocol));

    internal IReadOnlyList<PluginTokenizerRegistration> Tokenizers { get; private init; } = [];

    internal IReadOnlyList<PluginFormatterRegistration> Formatters { get; private init; } = [];

    internal IReadOnlyList<PluginNotifierRegistration> Notifiers { get; private init; } = [];

    /// <summary>Gets the web search providers that plugins contributed.</summary>
    public IReadOnlyList<IWebSearchBackend> SearchBackends { get; private init; } = [];

    /// <summary>Gets the account logins that plugins contributed.</summary>
    public IReadOnlyList<IAuthenticationIntegration> Integrations { get; private init; } = [];

    /// <summary>Finds a plugin's account login by the id a provider entry names.</summary>
    public IAuthenticationIntegration? FindIntegration(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return Integrations.FirstOrDefault(
            integration => string.Equals(integration.Id, id.Trim(), StringComparison.Ordinal));
    }

    private PluginCatalog(
        IReadOnlyList<ITool> planTools,
        IReadOnlyList<ITool> workTools,
        IReadOnlyList<IMultimodalTool> planMultimodalTools,
        IReadOnlyList<IMultimodalTool> workMultimodalTools,
        IReadOnlyList<IApprovalClassifier> classifiers,
        IReadOnlyList<ISlashCommand> commands,
        IReadOnlyList<IPluginHook> hooks,
        IReadOnlyList<IPluginRawHook> rawHooks,
        IReadOnlyList<IPluginClientFactory> clients,
        IReadOnlyList<PluginInfo> plugins,
        IReadOnlyList<string> notes,
        IReadOnlySet<string> toolNames,
        IReadOnlyList<LoadedPlugin> instances,
        IReadOnlyList<PluginPlaceholderRegistration> placeholders,
        IReadOnlyList<PluginStatusFieldRegistration> statusFields,
        IReadOnlyList<PluginActivationFailure> failures,
        PluginReplacements replacements,
        IReadOnlyList<PluginCliRegistration> cliCommands,
        IReadOnlySet<string> readOnlyNetworkTools)
    {
        PlanTools = planTools;
        WorkTools = workTools;
        PlanMultimodalTools = planMultimodalTools;
        WorkMultimodalTools = workMultimodalTools;
        Classifiers = classifiers;
        Commands = commands;
        Hooks = hooks;
        RawHooks = rawHooks;
        Plugins = plugins;
        Notes = notes;
        ToolNames = toolNames;
        Placeholders = placeholders;
        StatusFields = statusFields;
        var statusNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in statusFields)
        {
            statusNames.Add(field.Name);
        }

        StatusFieldNames = statusNames;
        Failures = failures;
        _clients = [.. clients.Where(static factory => !factory.OverridesBuiltIn)];
        _overrides = [.. clients.Where(static factory => factory.OverridesBuiltIn)];
        _instances = instances;
        Replacements = replacements;
        CliCommands = cliCommands;
        ReadOnlyNetworkTools = readOnlyNetworkTools;
    }

    public static PluginCatalog Empty { get; } = new(
        [],
        [],
        [],
        [],
        [],
        [],
        [],
        [],
        [],
        [],
        [],
        new HashSet<string>(StringComparer.Ordinal),
        [],
        [],
        [],
        [],
        PluginReplacements.Empty,
        [],
        new HashSet<string>(StringComparer.Ordinal));

    public IReadOnlyList<ITool> PlanTools { get; }

    public IReadOnlyList<ITool> WorkTools { get; }

    public IReadOnlyList<IMultimodalTool> PlanMultimodalTools { get; }

    public IReadOnlyList<IMultimodalTool> WorkMultimodalTools { get; }

    public IReadOnlyList<IApprovalClassifier> Classifiers { get; }

    public IReadOnlyList<ISlashCommand> Commands { get; }

    public IReadOnlyList<IPluginHook> Hooks { get; }

    public IReadOnlyList<IPluginRawHook> RawHooks { get; }

    internal IReadOnlyDictionary<IPluginRawHook, string>? RawHookOwners { get; private init; }

    public IReadOnlyList<PluginInfo> Plugins { get; }

    public IReadOnlyList<string> Notes { get; }

    public IReadOnlySet<string> ToolNames { get; }

    public IReadOnlyList<PluginPlaceholderRegistration> Placeholders { get; }

    public IReadOnlyList<PluginStatusFieldRegistration> StatusFields { get; }

    public IReadOnlySet<string> StatusFieldNames { get; }

    public IReadOnlyList<PluginActivationFailure> Failures { get; }

    /// <summary>Built-in tools that plugins replace.</summary>
    public PluginReplacements Replacements { get; }

    /// <summary>Process commands from plugins that loaded.</summary>
    public IReadOnlyList<PluginCliRegistration> CliCommands { get; }

    /// <summary>
    /// Gets tools from Home plugins that declare their Read-only Network calls
    /// need no prompt. Project plugins never appear here.
    /// </summary>
    public IReadOnlySet<string> ReadOnlyNetworkTools { get; }

    /// <summary>Gets the slash verbs that plugins take over from the host.</summary>
    public IReadOnlyList<ISlashCommand> OverridingCommands =>
        [.. Commands.Where(static command => command is DiskCommand { OverridesBuiltIn: true })];

    /// <param name="loading">Receives each plugin directory name before that plugin activates.</param>
    /// <param name="cancellationToken">Checked before each plugin; a plugin that started activating finishes.</param>
    /// <param name="homeOnly">Skips the workspace's own plugins. A command that runs outside a trusted session loads only the operator's.</param>
    /// <param name="showRawHookNotices">Announces successful raw hook registrations.</param>
    public static PluginCatalog Load(
        CrystalHome home,
        Workspace workspace,
        bool enabled,
        SessionToolHost? host = null,
        Action<string>? loading = null,
        CancellationToken cancellationToken = default,
        bool homeOnly = false,
        bool showRawHookNotices = true)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(workspace);
        if (!enabled)
        {
            return Empty;
        }

        host ??= new SessionToolHost(
            workspace,
            home,
            static () => string.Empty,
            static () => string.Empty);

        var notes = new List<string>();
        var discovered = new PluginDiscovery(home).Collect(workspace.Root, notes, homeOnly);
        var replacements = new PluginReplacements();
        var cliCommands = new List<PluginCliRegistration>();
        var plan = new List<ITool>();
        var work = new List<ITool>();
        var planMultimodal = new List<IMultimodalTool>();
        var workMultimodal = new List<IMultimodalTool>();
        var classifiers = new List<IApprovalClassifier>();
        var commands = new List<ISlashCommand>();
        var hooks = new List<IPluginHook>();
        var rawHooks = new List<IPluginRawHook>();
        var rawHookOwners = new Dictionary<IPluginRawHook, string>(ReferenceEqualityComparer.Instance);
        var clients = new List<IPluginClientFactory>();
        var plugins = new List<PluginInfo>();
        var instances = new List<LoadedPlugin>();
        var placeholders = new List<PluginPlaceholderRegistration>();
        var statusFields = new List<PluginStatusFieldRegistration>();
        var estimators = new Dictionary<EstimatorSelection, ITokenEstimator>();
        var tokenizers = new List<PluginTokenizerRegistration>();
        var formatters = new List<PluginFormatterRegistration>();
        var notifiers = new List<PluginNotifierRegistration>();
        var integrations = new List<IAuthenticationIntegration>();
        var integrationIds = new HashSet<string>(StringComparer.Ordinal);
        var searchBackends = new List<IWebSearchBackend>();
        var failures = new List<PluginActivationFailure>();
        var toolNames = new HashSet<string>(StringComparer.Ordinal);
        var readOnlyNetworkTools = new HashSet<string>(StringComparer.Ordinal);
        var commandNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pluginNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var placeholderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var statusFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            loading?.Invoke(item.DirectoryName);
            if (!TryActivate(item, out var plugin, out var error) || plugin is null)
            {
                Skip(item, error);
                continue;
            }

            if (string.IsNullOrWhiteSpace(plugin.Name) || !pluginNames.Add(plugin.Name.Trim()))
            {
                Skip(item, "plugin name is missing or already registered.");
                continue;
            }

            DiskContribution contribution;
            try
            {
                contribution = plugin.Contribute();
            }
            catch (Exception exception)
            {
                Skip(item, exception.Message);
                continue;
            }

            var toolCount = AddTools(
                item.DirectoryName,
                item.Source,
                contribution,
                host,
                toolNames,
                readOnlyNetworkTools,
                notes,
                plan,
                work,
                planMultimodal,
                workMultimodal,
                replacements);
            var commandCount = AddCommands(item.DirectoryName, contribution, commandNames, notes, commands);
            var clientCount = AddClients(item.DirectoryName, contribution, notes, clients);
            var classifierCount = AddClassifiers(item.DirectoryName, contribution, notes, classifiers);
            var hookCount = AddHooks(item.DirectoryName, contribution, notes, hooks);
            var rawHookCount = AddRawHooks(item.DirectoryName, contribution, notes, rawHooks, rawHookOwners, showRawHookNotices);
            AddCliCommands(item.DirectoryName, contribution, notes, cliCommands);
            AddAuthentications(item.DirectoryName, contribution, integrationIds, notes, integrations);
            AddSearchBackends(item.DirectoryName, contribution, notes, searchBackends);
            foreach (var estimator in contribution.TokenEstimators)
            {
                try
                {
                    var name = estimator.Name;
                    if (!EstimatorSelection.ValidName(name) || !EstimatorSelection.ValidName(item.DirectoryName)
                        || !estimators.TryAdd(new("plugin", name, item.DirectoryName), estimator))
                    {
                        notes.Add($"Plugin '{item.DirectoryName}' supplied an invalid or duplicate token estimator.");
                    }
                }
                catch (Exception)
                {
                    notes.Add($"Plugin '{item.DirectoryName}' could not register a token estimator.");
                }
            }

            PluginTokenizerAdmission.Add(item.DirectoryName, contribution.Tokenizers, tokenizers, notes);
            PluginFormatterAdmission.Add(item.DirectoryName, contribution.Formatters, formatters, notes);
            PluginNotifierAdmission.Add(item.DirectoryName, contribution.Notifiers, notifiers, notes);
            AddPlaceholders(
                item.DirectoryName,
                contribution,
                placeholderNames,
                notes,
                placeholders);
            AddStatusFields(
                item.DirectoryName,
                contribution,
                statusFieldNames,
                notes,
                statusFields);
            if (plugin is IPluginModelClient)
            {
                notes.Add(
                    $"Plugin '{item.DirectoryName}' can call the session and review models.");
            }

            instances.Add(new LoadedPlugin(item.DirectoryName, plugin));
            plugins.Add(new PluginInfo(
                item.DirectoryName,
                item.Source,
                plugin.Name.Trim(),
                toolCount,
                commandCount,
                hookCount,
                rawHookCount,
                clientCount,
                classifierCount));
        }

        return new PluginCatalog(
            plan,
            work,
            planMultimodal,
            workMultimodal,
            classifiers,
            commands,
            hooks,
            rawHooks,
            clients,
            plugins,
            notes,
            toolNames,
            instances,
            placeholders,
            statusFields,
            failures,
            replacements,
            cliCommands,
            readOnlyNetworkTools)
        {
            Estimators = estimators,
            Tokenizers = tokenizers.ToArray(),
            Formatters = formatters.ToArray(),
            Notifiers = notifiers.ToArray(),
            Integrations = integrations,
            SearchBackends = searchBackends,
            RawHookOwners = rawHookOwners
        };

        void Skip(DiscoveredPlugin item, string reason)
        {
            notes.Add($"Plugin '{item.DirectoryName}' was skipped: {reason}");
            failures.Add(new PluginActivationFailure(item.DirectoryName, item.Source, reason));
        }
    }

    public void Attach(IPluginEnvironment environment, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(note);
        foreach (var instance in _instances)
        {
            try
            {
                instance.Plugin.Attach(environment);
            }
            catch (Exception exception)
            {
                note($"Plugin '{instance.DirectoryName}' could not be attached: {exception.Message}");
            }
        }
    }

    public void AttachSession(IPluginModels models, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(note);
        foreach (var instance in _instances)
        {
            try
            {
                instance.Plugin.AttachSession(models);
            }
            catch (Exception exception)
            {
                note(
                    $"Plugin '{instance.DirectoryName}' could not receive model facts: {exception.Message}");
            }
        }
    }

    public void AttachClients(IPluginClients clients, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(note);
        foreach (var instance in _instances)
        {
            if (instance.Plugin is not IPluginModelClient client)
            {
                continue;
            }

            try
            {
                client.AttachClients(clients);
            }
            catch (Exception exception)
            {
                note(
                    $"Plugin '{instance.DirectoryName}' could not receive model clients: {exception.Message}");
            }
        }
    }

    public void AttachDataDirectories(CrystalHome home, string workspaceRoot, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentNullException.ThrowIfNull(note);
        foreach (var instance in _instances)
        {
            if (instance.Plugin is not IPluginDataDirectory data)
            {
                continue;
            }

            try
            {
                var paths = ExtensionDataPaths.Resolve(
                    home,
                    workspaceRoot,
                    ExtensionDataKind.Plugins,
                    instance.DirectoryName);
                _ = paths.EnsureCreated();
                data.AttachDataDirectories(paths.GlobalDirectory, paths.ProjectDirectory);
            }
            catch (Exception exception)
            {
                note(
                    $"Plugin '{instance.DirectoryName}' could not receive data directories: {exception.Message}");
            }
        }
    }

    public void AttachStatus(PluginStatusBoard board, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(note);
        foreach (var instance in _instances)
        {
            var owned = new List<string>();
            foreach (var field in StatusFields)
            {
                if (string.Equals(field.DirectoryName, instance.DirectoryName, StringComparison.Ordinal))
                {
                    owned.Add(field.Name);
                }
            }

            if (owned.Count == 0)
            {
                continue;
            }

            var sink = board.Open(instance.DirectoryName, owned);
            try
            {
                instance.Plugin.AttachStatus(sink);
            }
            catch (Exception exception)
            {
                board.Close(sink);
                note(
                    $"Plugin '{instance.DirectoryName}' could not receive status updates: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Creates a client from a factory that takes over the active protocol
    /// from the built-in adapters, or returns false when none does.
    /// </summary>
    public bool TryCreateOverrideClient(
        HarnessSettings settings,
        string apiKey,
        out IStreamingChatClient? client) =>
        TryCreateOverrideClient(settings, new ProviderCredential(apiKey), out client);

    public bool TryCreateOverrideClient(
        HarnessSettings settings,
        ProviderCredential credential,
        out IStreamingChatClient? client) =>
        TryCreateOverrideClient(settings, credential, null, out client);

    internal bool TryCreateOverrideClient(
        HarnessSettings settings,
        ProviderCredential credential,
        Func<ProviderRequestContext>? requestContext,
        out IStreamingChatClient? client)
    {
        ArgumentNullException.ThrowIfNull(settings);
        client = null;
        var protocol = settings.ActiveProvider.Protocol.Value;
        foreach (var factory in _overrides)
        {
            if (!factory.CanCreate(protocol))
            {
                continue;
            }

            client = factory.Create(PluginClientRequests.From(settings, credential, requestContext));
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether an override factory owns the active protocol. A caller asks this
    /// before building the image client so both clients come from one factory.
    /// </summary>
    public bool OverridesProtocol(HarnessSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var protocol = settings.ActiveProvider.Protocol.Value;
        return _overrides.Any(factory => factory.CanCreate(protocol));
    }

    public bool TryCreateClient(HarnessSettings settings, string apiKey, out IStreamingChatClient? client) =>
        TryCreateClient(settings, new ProviderCredential(apiKey), out client);

    public bool TryCreateClient(HarnessSettings settings, ProviderCredential credential, out IStreamingChatClient? client) =>
        TryCreateClient(settings, credential, null, out client);

    internal bool TryCreateClient(
        HarnessSettings settings,
        ProviderCredential credential,
        Func<ProviderRequestContext>? requestContext,
        out IStreamingChatClient? client)
    {
        ArgumentNullException.ThrowIfNull(settings);
        client = null;
        var protocol = settings.ActiveProvider.Protocol.Value;
        foreach (var factory in _clients)
        {
            if (!factory.CanCreate(protocol))
            {
                continue;
            }

            client = factory.Create(PluginClientRequests.From(settings, credential, requestContext));
            return true;
        }

        return false;
    }

    public IStreamingMultimodalChatClient? CreateMultimodal(HarnessSettings settings, string apiKey) =>
        CreateMultimodal(settings, new ProviderCredential(apiKey));

    public IStreamingMultimodalChatClient? CreateMultimodal(HarnessSettings settings, ProviderCredential credential) =>
        CreateMultimodal(settings, credential, null);

    internal IStreamingMultimodalChatClient? CreateMultimodal(
        HarnessSettings settings, ProviderCredential credential, Func<ProviderRequestContext>? requestContext)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!ResourceKinds.All.Any(kind => ResourceKinds.Accepts(settings.ActiveModel, kind)))
        {
            return null;
        }

        var protocol = settings.ActiveProvider.Protocol.Value;
        foreach (var factory in _overrides.Concat(_clients))
        {
            if (!factory.CanCreate(protocol))
            {
                continue;
            }

            return factory.CreateMultimodal(PluginClientRequests.From(settings, credential, requestContext));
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
        foreach (var command in Commands)
        {
            if (!string.Equals(command.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            command.Execute(argument, output);
            return true;
        }

        return false;
    }

    public IEnumerable<string> Describe(bool enabled)
    {
        yield return $"Plugins ({Plugins.Count}, {(enabled ? "On" : "Off")})";
        foreach (var plugin in Plugins)
        {
            var source = plugin.Source == PluginSource.Home ? "Home" : "Project";
            yield return
                $"  {source}  {plugin.DirectoryName}  {plugin.Name}  "
                + $"tools {plugin.Tools}, commands {plugin.Commands}, hooks {plugin.Hooks}, "
                + $"raw hooks {plugin.RawHooks}";
        }
    }

    private static bool TryActivate(DiscoveredPlugin item, out CrystalCode.Plugins.Interfaces.IPlugin? plugin, out string error)
    {
        plugin = null;
        error = string.Empty;
        try
        {
            if (!File.Exists(item.Manifest.AssemblyPath))
            {
                error = "assembly was not found.";
                return false;
            }

            var entryName = Path.GetFileNameWithoutExtension(item.Manifest.AssemblyPath);
            if (PluginLoadContext.IsHostAssemblyName(entryName))
            {
                error = "host assemblies cannot be loaded as plugins.";
                return false;
            }

            var context = new PluginLoadContext(item.Manifest.AssemblyPath);
            var assembly = context.LoadFromAssemblyPath(item.Manifest.AssemblyPath);
            var type = assembly.GetType(item.Manifest.TypeName, throwOnError: false, ignoreCase: false);
            if (type is null
                || type.IsAbstract
                || type.IsInterface
                || !typeof(CrystalCode.Plugins.Interfaces.IPlugin).IsAssignableFrom(type))
            {
                error = $"type '{item.Manifest.TypeName}' does not implement IPlugin.";
                return false;
            }

            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                error = $"type '{item.Manifest.TypeName}' needs a public parameterless constructor.";
                return false;
            }

            if (Activator.CreateInstance(type) is not CrystalCode.Plugins.Interfaces.IPlugin created)
            {
                error = $"type '{item.Manifest.TypeName}' could not be created.";
                return false;
            }

            plugin = created;
            return true;
        }
        catch (Exception exception)
        {
            error = string.IsNullOrWhiteSpace(exception.Message)
                ? "the assembly could not be loaded."
                : exception.Message;
            return false;
        }
    }

    private static int AddTools(
        string directoryName,
        PluginSource source,
        DiskContribution contribution,
        SessionToolHost host,
        HashSet<string> names,
        HashSet<string> readOnlyNetworkTools,
        IList<string> notes,
        List<ITool> plan,
        List<ITool> work,
        List<IMultimodalTool> planMultimodal,
        List<IMultimodalTool> workMultimodal,
        PluginReplacements replacements)
    {
        var added = 0;
        foreach (var contributionTool in contribution.Tools)
        {
            if (contributionTool is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing tool.");
                continue;
            }

            var name = contributionTool.Name?.Trim() ?? string.Empty;
            if (contributionTool.ReplacesBuiltIn)
            {
                if (AddReplacement(directoryName, name, contributionTool, host, notes, replacements))
                {
                    added++;
                }

                continue;
            }

            if (!ExternalToolNames.IsToolName(name) || !names.Add(name))
            {
                notes.Add($"Plugin '{directoryName}' omitted tool '{contributionTool.Name}'.");
                continue;
            }

            var tool = contributionTool.Tool;
            if (tool is IHostTool hosted)
            {
                tool = new PluginHostTool(hosted, host, directoryName);
            }

            if (tool is null || !string.Equals(tool.Definition.Name, name, StringComparison.Ordinal))
            {
                names.Remove(name);
                notes.Add($"Plugin '{directoryName}' omitted tool '{name}' because its definition name differs.");
                continue;
            }

            var catalogs = contributionTool.Catalogs;
            if (catalogs is null)
            {
                names.Remove(name);
                notes.Add($"Plugin '{directoryName}' omitted tool '{name}' because it has no catalogs.");
                continue;
            }

            if (catalogs.Contains(PluginToolCatalog.Work))
            {
                work.Add(tool);
            }

            if (catalogs.Contains(PluginToolCatalog.Plan))
            {
                plan.Add(tool);
            }

            if (contributionTool.AutoApprovesReadOnlyNetwork && source == PluginSource.Home)
            {
                readOnlyNetworkTools.Add(name);
            }

            var multimodal = contributionTool.Multimodal;
            if (multimodal is IHostMultimodalTool hostedMultimodal)
            {
                multimodal = new PluginHostMultimodalTool(hostedMultimodal, host, directoryName);
            }

            if (multimodal is not null)
            {
                if (string.Equals(multimodal.Definition.Name, name, StringComparison.Ordinal))
                {
                    if (catalogs.Contains(PluginToolCatalog.Work))
                    {
                        workMultimodal.Add(multimodal);
                    }

                    if (catalogs.Contains(PluginToolCatalog.Plan))
                    {
                        planMultimodal.Add(multimodal);
                    }
                }
                else
                {
                    notes.Add(
                        $"Plugin '{directoryName}' omitted multimodal tool '{multimodal.Definition.Name}' "
                        + $"because it must match '{name}'.");
                }
            }

            added++;
        }

        return added;
    }

    private static bool AddReplacement(
        string directoryName,
        string name,
        IPluginTool contributionTool,
        SessionToolHost host,
        IList<string> notes,
        PluginReplacements replacements)
    {
        if (!ExternalToolNames.IsReserved(name)
            || contributionTool.Catalogs is null
            || contributionTool.Tool is null)
        {
            notes.Add($"Plugin '{directoryName}' omitted replacement '{name}' because it is not a built-in tool.");
            return false;
        }

        var tool = contributionTool.Tool is IHostTool hosted
            ? new PluginHostTool(hosted, host, directoryName)
            : contributionTool.Tool;
        var multimodal = contributionTool.Multimodal is IHostMultimodalTool hostedMultimodal
            ? new PluginHostMultimodalTool(hostedMultimodal, host, directoryName)
            : contributionTool.Multimodal;
        if (!string.Equals(tool.Definition.Name, name, StringComparison.Ordinal)
            || (multimodal is not null
                && !string.Equals(multimodal.Definition.Name, name, StringComparison.Ordinal)))
        {
            notes.Add($"Plugin '{directoryName}' omitted replacement '{name}' because its definition name differs.");
            return false;
        }

        var replaced = false;
        foreach (var catalog in Enum.GetValues<HostToolCatalog>())
        {
            var member = catalog == HostToolCatalog.Plan ? PluginToolCatalog.Plan : PluginToolCatalog.Work;
            if (!contributionTool.Catalogs.Contains(member))
            {
                continue;
            }

            if (replacements.TryAdd(catalog, name, tool, multimodal))
            {
                replaced = true;
            }
            else
            {
                notes.Add($"Plugin '{directoryName}' omitted replacement '{name}' because another plugin already replaced it.");
            }
        }

        if (replaced)
        {
            notes.Add($"Plugin '{directoryName}' replaces built-in tool '{name}'.");
        }

        return replaced;
    }

    private static void AddCliCommands(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<PluginCliRegistration> commands)
    {
        foreach (var command in contribution.CliCommands)
        {
            var name = command?.Name?.Trim();
            if (!IsCommandName(name)
                || commands.Any(item => string.Equals(item.Command.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                notes.Add($"Plugin '{directoryName}' omitted process command '{command?.Name}'.");
                continue;
            }

            commands.Add(new PluginCliRegistration(directoryName, command!));
        }
    }

    private static void AddPlaceholders(
        string directoryName,
        DiskContribution contribution,
        HashSet<string> names,
        IList<string> notes,
        List<PluginPlaceholderRegistration> placeholders)
    {
        foreach (var placeholder in contribution.Placeholders)
        {
            if (PluginPlaceholderAdmission.TryAdmit(
                    directoryName,
                    placeholder,
                    names,
                    notes,
                    out var registration)
                && registration is not null)
            {
                placeholders.Add(registration);
            }
        }
    }

    private static void AddStatusFields(
        string directoryName,
        DiskContribution contribution,
        HashSet<string> names,
        IList<string> notes,
        List<PluginStatusFieldRegistration> statusFields)
    {
        foreach (var field in contribution.StatusFields)
        {
            if (PluginStatusFieldAdmission.TryAdmit(
                    directoryName,
                    field,
                    names,
                    notes,
                    out var registration)
                && registration is not null)
            {
                statusFields.Add(registration);
            }
        }
    }

    private static int AddCommands(
        string directoryName,
        DiskContribution contribution,
        HashSet<string> names,
        IList<string> notes,
        List<ISlashCommand> commands)
    {
        var added = 0;
        foreach (var command in contribution.Commands)
        {
            if (command is null
                || !IsCommandName(command.Name)
                || (!command.OverridesBuiltIn && SlashCatalog.TryMatch(command.Name, out _)))
            {
                notes.Add($"Plugin '{directoryName}' omitted command '{command?.Name}'.");
                continue;
            }

            if (!names.Add(command.Name.Trim()))
            {
                notes.Add($"Plugin '{directoryName}' omitted duplicate command '{command.Name}'.");
                continue;
            }

            commands.Add(new DiskCommand(command));
            added++;
            if (command.OverridesBuiltIn && SlashCatalog.TryMatch(command.Name, out _))
            {
                notes.Add($"Plugin '{directoryName}' takes over built-in command '{command.Name.Trim()}'.");
            }
        }

        return added;
    }

    private static int AddClients(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<IPluginClientFactory> clients)
    {
        var added = 0;
        foreach (var factory in contribution.Clients)
        {
            if (factory is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing client factory.");
                continue;
            }

            if (!factory.OverridesBuiltIn && ClaimsBuiltInProtocol(factory, out var protocol))
            {
                notes.Add(
                    $"Plugin '{directoryName}' omitted a client factory because it claims built-in protocol '{protocol}'.");
                continue;
            }

            if (factory.OverridesBuiltIn)
            {
                notes.Add($"Plugin '{directoryName}' registered a client factory that can take over built-in protocols.");
            }

            clients.Add(factory);
            added++;
        }

        return added;
    }

    private static void AddAuthentications(
        string directoryName,
        DiskContribution contribution,
        HashSet<string> ids,
        IList<string> notes,
        List<IAuthenticationIntegration> integrations)
    {
        foreach (var authentication in contribution.Authentications)
        {
            if (authentication is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing account login.");
                continue;
            }

            string id;
            try
            {
                id = authentication.Id;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                notes.Add($"Plugin '{directoryName}' omitted an account login whose id could not be read.");
                continue;
            }

            if (!IsIntegrationId(id) || !ids.Add(id))
            {
                notes.Add($"Plugin '{directoryName}' omitted an account login with a missing, invalid, or repeated id.");
                continue;
            }

            integrations.Add(new DiskAuthenticationIntegration(directoryName, authentication));
            notes.Add($"Plugin '{directoryName}' registered the account login '{id}'.");
        }
    }

    private static void AddSearchBackends(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<IWebSearchBackend> backends)
    {
        foreach (var backend in contribution.SearchBackends)
        {
            if (backend is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing search provider.");
                continue;
            }

            string name;
            try
            {
                name = backend.Name;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                notes.Add($"Plugin '{directoryName}' omitted a search provider whose name could not be read.");
                continue;
            }

            if (!WebToolSettings.IsValidName(name)
                || name != name.ToLowerInvariant()
                || backends.Any(existing => existing.Name == name))
            {
                notes.Add($"Plugin '{directoryName}' omitted a search provider with a missing, invalid, or repeated name.");
                continue;
            }

            backends.Add(new DiskSearchBackend(directoryName, backend));
            notes.Add($"Plugin '{directoryName}' registered the search provider '{name}'.");
        }
    }

    private static bool IsIntegrationId(string? id) =>
        id is { Length: >= 1 and <= 64 }
        && char.IsAsciiLetter(id[0])
        && id.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static int AddClassifiers(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<IApprovalClassifier> classifiers)
    {
        var added = 0;
        foreach (var classifier in contribution.Classifiers)
        {
            if (classifier is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing classifier.");
                continue;
            }

            classifiers.Add(new DiskClassifier(classifier));
            added++;
        }

        return added;
    }

    private static int AddHooks(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<IPluginHook> hooks)
    {
        var added = 0;
        foreach (var hook in contribution.Hooks)
        {
            if (hook is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing hook.");
                continue;
            }

            hooks.Add(hook);
            added++;
        }

        return added;
    }

    private static int AddRawHooks(
        string directoryName,
        DiskContribution contribution,
        IList<string> notes,
        List<IPluginRawHook> rawHooks,
        IDictionary<IPluginRawHook, string> owners,
        bool showRawHookNotices)
    {
        var added = 0;
        foreach (var hook in contribution.RawHooks)
        {
            if (hook is null)
            {
                notes.Add($"Plugin '{directoryName}' omitted a missing raw hook.");
                continue;
            }

            rawHooks.Add(hook);
            owners.TryAdd(hook, directoryName);
            added++;
        }

        if (showRawHookNotices && added > 0)
        {
            notes.Add(
                added == 1
                    ? $"Plugin '{directoryName}' registered a raw hook."
                    : $"Plugin '{directoryName}' registered {added} raw hooks.");
        }

        return added;
    }

    private static bool ClaimsBuiltInProtocol(IPluginClientFactory factory, out string protocol)
    {
        foreach (var candidate in BuiltInProtocols)
        {
            try
            {
                if (factory.CanCreate(candidate))
                {
                    protocol = candidate;
                    return true;
                }
            }
            catch (Exception)
            {
                protocol = candidate;
                return true;
            }
        }

        protocol = string.Empty;
        return false;
    }

    private static bool IsCommandName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > PluginFiles.MaximumNameLength)
        {
            return false;
        }

        if (!char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        for (var index = 1; index < name.Length; index++)
        {
            var character = name[index];
            if (!char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-')
            {
                return false;
            }
        }

        return true;
    }

    private sealed record LoadedPlugin(string DirectoryName, CrystalCode.Plugins.Interfaces.IPlugin Plugin);
}
