using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Approvals.Interfaces;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Estimation;
using CrystalCode.Plugins.Estimation.Interfaces;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Formatting;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings.Interfaces;
using CrystalCode.Engine.Mcp;
using CrystalCode.Engine.Modes;
using CrystalCode.Engine.Notifications;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions.Arguments;
using CrystalCode.Engine.Sessions.Catalogs;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Sessions.Exports;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Sessions.Pursue.Interfaces;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Skills;
using CrystalCode.Storage.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Web;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Questions.Interfaces;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Engine.Tools.Resources;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Commands;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Models;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// One coding conversation: Plan/Work catalogs, approval, turns, compaction,
/// queue, and persistence. It draws nothing. A front end supplies an
/// <see cref="ISessionObserver"/> that receives <see cref="SessionEvent"/>
/// values, answers prompts, and drives the session through its public methods.
/// </summary>
public sealed class CodingSession : ITurnObserver
{
    private ToolInvocationPolicy _childPolicy = null!;
    private readonly ChildModels _childModels;
    private readonly SemaphoreSlim _approvalQueue = new(1, 1);
    private readonly SemaphoreSlim _operatorGate = new(1, 1);
    private ImmutableHashSet<ProviderName> _disabledNativeTools = [];
    private readonly AsyncLocal<bool> _insideApprovalPolicy = new();
    private readonly SessionEvents _events;
    private readonly object _childGate = new();
    private readonly HashSet<string> _runningChildren = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ChildClients> _childClients = new(StringComparer.Ordinal);
    private SemaphoreSlim _childSlots = new(4, 4);
    private IReadOnlyList<ChatItem>? _parentModelContext;
    private int _turnModelCallsBaseline;
    private int _turnToolCallsBaseline;
    private bool _childParentPlanMode;
    // A child never gets more than Plan from a custom mode, because a mode's
    // tool list names the parent's tools, not the child's.
    private bool InPlanCeiling => _planMode || _customMode is not null;
    private bool EffectiveChildPlanMode => _childParentPlanMode || InPlanCeiling;
    private bool _parentContextEstimated;
    private ContextAnchor? _contextAnchor;
    private SharedTurnBudget? _sharedBudget;
    private PursueState? _pursue;
    private bool _pursueResume;
    private readonly SessionUsage _usage;

    private ToolCatalog WithTask(
        ToolCatalog catalog,
        bool planMode,
        IReadOnlyList<string>? disabledBuiltInTools = null)
    {
        if (!_settings.Agents.Enabled
            || (disabledBuiltInTools ?? _settings.DisabledBuiltInTools.For(planMode)).Contains(TaskTool.ToolName))
        {
            return catalog;
        }
        var available = AvailableAgents(planMode).ToArray();
        if (available.Length == 0)
        {
            return catalog;
        }
        var task = new TaskTool(string.Join("\n", available.Select(agent => agent.Name + ": " + agent.Description)), RunChildAsync);
        var registry = new PluginRegistry();
        registry.Add(new AgentToolsPlugin(task));
        return new ToolCatalog(catalog.Definitions.Select(definition => catalog.Find(definition.Name)!)
            .Concat(registry.CreateTools(_workspace, _todos, _questions,
                planMode ? HostToolCatalog.Plan : HostToolCatalog.Work)));
    }

    private IEnumerable<AgentDefinition> AvailableAgents(bool? planMode = null)
    {
        var catalog = AgentCatalog.Load(_home, _workspace.Root, _settings.Agents);
        var plan = planMode ?? (_turnActive ? EffectiveChildPlanMode : _planMode);
        var planNames = plan
            ? WorkspaceCatalog.CreatePlan(_workspace, new TodoList(), _questions, _plugins, _skills, _external,
                _loadedPlugins, _settings.DisabledBuiltInTools.For(true),
                McpPlanTools(), CreateResourceDescribers(), WebTools()).Definitions.Select(tool => tool.Name)
                .Concat(ViewResourceTool.Names).ToHashSet(StringComparer.Ordinal)
            : null;
        return _childModels.Available(catalog, _settings, _thinkingEffort, planNames);
    }

    private ChildClients GetChildClients(HarnessSettings selected)
    {
        var key = JsonSerializer.Serialize(new { selected.Provider.Value, selected.Model, selected.ServiceTier, selected.Speed, selected.MaxOutputTokens });
        lock (_childGate)
        {
            if (_childClients.TryGetValue(key, out var clients))
            {
                return clients;
            }
            var text = CreateClient(selected);
            try
            {
                clients = new ChildClients(text, CreateMultimodalClient(selected));
                _childClients.Add(key, clients);
                return clients;
            }
            catch
            {
                DisposeClient(text);
                throw;
            }
        }
    }

    private static bool ChildToolAllowed(string name) => name is not ("task" or "question"
        or "bash_start" or "bash_status" or "bash_logs" or "bash_stop");

    private ToolCatalog ChildCatalog(TodoList todos) => EffectiveChildPlanMode
        ? WorkspaceCatalog.CreatePlan(_workspace, todos, _questions, _plugins, _skills, _external,
            _loadedPlugins, _settings.DisabledBuiltInTools.For(true),
            McpPlanTools(), CreateResourceDescribers(), WebTools())
        : WorkspaceCatalog.CreateWork(_workspace, todos, _questions, _plugins, _skills, _external,
            _settings.BashTimeoutSeconds, _loadedPlugins,
            disabledBuiltInTools: _settings.DisabledBuiltInTools.For(false),
            mcpTools: McpWorkTools(), describers: CreateResourceDescribers(), webTools: WebTools());

    private IReadOnlyList<IMultimodalTool> ChildMultimodalTools(
        TodoList todos, HarnessSettings selected, IStreamingMultimodalChatClient? client)
    {
        var catalog = EffectiveChildPlanMode ? HostToolCatalog.Plan : HostToolCatalog.Work;
        if (client is null)
        {
            return [];
        }

        var tools = new List<IMultimodalTool>();
        if (SupportsImageInput(selected, client))
        {
            tools.AddRange(_plugins.CreateMultimodalTools(_workspace, todos, _questions, catalog));
            tools.AddRange(EffectiveChildPlanMode ? _mcp.PlanMultimodalTools : _mcp.WorkMultimodalTools);
            tools.AddRange(EffectiveChildPlanMode ? _loadedPlugins.PlanMultimodalTools : _loadedPlugins.WorkMultimodalTools);
            tools.AddRange(EffectiveChildPlanMode ? _external.PlanMultimodalTools : _external.WorkMultimodalTools);
        }

        tools.AddRange(ViewResourceTool.ForSession(_workspace, selected.ActiveModel, client.Capabilities));
        var replaced = _loadedPlugins.Replacements.Apply(tools, catalog);
        var disabled = _settings.DisabledBuiltInTools.For(EffectiveChildPlanMode);
        return replaced.Where(tool => !disabled.Contains(tool.Definition.Name)).ToArray();
    }

    private async Task<string> RunChildAsync(string agent, string label, string prompt, string? sessionId,
        string parentCallId, CancellationToken cancellationToken)
    {
        var definition = AvailableAgents().FirstOrDefault(item => item.Name == agent)
            ?? throw new ArgumentException("The requested Agent is not available.", nameof(agent));
        ChildSessionDocument child;
        var invocation = Guid.NewGuid();
        var todos = new TodoList();
        var catalog = ChildCatalog(todos);
        lock (_childGate)
        {
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                if (!_children.TryGet(sessionId, out child!))
                {
                    throw new ArgumentException("The child session does not belong to this parent.", nameof(sessionId));
                }
                if (child.Agent != agent)
                {
                    throw new ArgumentException("The child session belongs to a different Agent.", nameof(agent));
                }
            }
            else
            {
                var selected = _childModels.ResolveForNewChild(definition.Model, _settings, _thinkingEffort);
                var client = ResourceKinds.All.Any(kind => ResourceKinds.Accepts(selected.ActiveModel, kind))
                    ? GetChildClients(selected).Multimodal
                    : null;
                var tools = catalog.Definitions.Select(tool => tool.Name)
                    .Concat(ChildMultimodalTools(todos, selected, client).Select(tool => tool.Definition.Name))
                    .Where(name => ChildToolAllowed(name) && (definition.Tools is null || definition.Tools.Contains(name)))
                    .Distinct(StringComparer.Ordinal).ToArray();
                child = new ChildSessionDocument
                {
                    Id = SessionStore.NewId(), Agent = agent, Label = label, Model = ChildModels.Snapshot(selected) with { Compaction = definition.Model.Compaction },
                    SystemPrompt = definition.Prompt, Tools = tools
                };
            }
            if (!_runningChildren.Add(child.Id))
            {
                throw new InvalidOperationException("This child session is already running.");
            }
            child = child with { Status = "queued", ParentCallId = parentCallId };
            _children.Set(child);
        }
        var entered = false;
        var observer = new ChildTurnObserver(child, invocation, definition.NativeTools, todos, _children, _events, _usage);
        todos.Replace(SessionMapper.ReadTodos(child.Todos));
        var archive = TranscriptCodec.Read(child.Archive.ToList());
        var images = _sessionStore.ReadAttachments(child.Attachments).Images;
        try
        {
            Publish(new ChildSessionChanged(child, invocation));
            await _childSlots.WaitAsync(cancellationToken);
            entered = true;
            _events.EnterChild(observer);
            observer.Start();
            child = observer.Document;
            if (child.Model.Provider is null || child.Model.Model is null)
            {
                throw new InvalidDataException("The saved child model snapshot is incomplete; the parent model will not be substituted.");
            }
            var selectedModel = _childModels.Resolve(child.Model, _settings, _thinkingEffort)
                .WithTier(new ProviderName(child.Model.Provider!), child.Model.Model!, child.Model.Tier)
                .WithSpeed(new ProviderName(child.Model.Provider!), child.Model.Model!, child.Model.Speed);
            using var estimation = BeginEstimation(selectedModel);
            var clients = GetChildClients(selectedModel);
            var items = TranscriptCodec.Read(child.Items.ToList());
            var directories = DirectoryAccessText.Render(_workspace.Access.Snapshot());
            var childPlan = EffectiveChildPlanMode || agent == "explore";
            var skillCatalog = child.Tools.Contains(SkillTool.ToolName) ? _skills : null;
            var facts = PromptContext.Create(_workspace.Root, selectedModel.Provider.Value, selectedModel.Model,
                childPlan ? "plan" : "work", string.Empty, _prompts.Instructions,
                now: child.PromptClock,
                sessionId: child.Id,
                approval: _approval.Value,
                directories: directories,
                disabledTools: BuiltInToolSelection.Format(
                    _settings.DisabledBuiltInTools.For(childPlan)))
                .WithSkillCatalog(skillCatalog);
            var system = AgentPrompt.Compose(_prompts, facts, _placeholders, child,
                definition.ManifestPath is null, EffectiveChildPlanMode, directories);

            if (items.FirstOrDefault() is ChatMessage { Role: var role } && role == ChatRole.System)
            {
                items[0] = new ChatMessage(ChatRole.System, system);
            }
            else
            {
                items.Insert(0, new ChatMessage(ChatRole.System, system));
            }
            var user = new ChatMessage(ChatRole.User, prompt);
            items.Add(user);
            archive.Add(user);
            observer.BeginConversation(items, archive);
            var allowed = child.Tools.Where(ChildToolAllowed).ToHashSet(StringComparer.Ordinal);
            catalog = ChildCatalog(todos);
            var filtered = new ToolCatalog(catalog.Definitions.Where(tool => allowed.Contains(tool.Name))
                .Select(tool => catalog.Find(tool.Name)!));
            var executor = new CallScreeningExecutor(new ToolExecutor(filtered,
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1),
                _childPolicy, HarnessExceptionMapper.MapAsync));
            observer.ContextWindow = selectedModel.ContextWindow;
            var limits = _settings.Agents.Limits.ToTurnLimits();
            async Task<CompactionOutcome> CompactAsync(IReadOnlyList<ChatItem> context, CancellationToken token)
            {
                observer.Conversation = context;
                var compactionLimits = LimitsFor(selectedModel);
                if (!ContextAccountant.ShouldCompact(context, observer.Anchor, observer.UsageAfterCompaction, compactionLimits))
                {
                    return new CompactionOutcome(context, CompactionKind.Unchanged);
                }
                HarnessSettings summarySelection;
                if (child.Model.Compaction is { Provider: not null, Model: not null } ownCompaction)
                {
                    try
                    {
                        summarySelection = _childModels.Resolve(ownCompaction, _settings, _thinkingEffort);
                    }
                    catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
                    {
                        observer.Emit(new ErrorWritten("Agent compaction model unavailable: " + exception.Message));
                        return new CompactionOutcome(context, CompactionKind.Exhausted);
                    }

                    compactionLimits = LimitsFor(selectedModel, summarySelection);
                }
                else
                {
                    summarySelection = selectedModel;
                    if (_settings.CompactionModel.Enabled)
                    {
                        var compaction = _settings.CompactionModel;
                        var selected = selectedModel.WithSelection(new ProviderName(compaction.Provider!), compaction.Model!);
                        summarySelection = selected.WithThinkingEffort(SideThinking(compaction.ThinkingEffort, selected.ActiveModel));
                    }
                }
                var summaryClient = CreateClient(summarySelection.WithOutputTokenCap(compactionLimits.SummaryOutputCap()), PluginHttpPurpose.Compaction);
                try
                {
                    var budgeted = new ChildSummaryClient(
                        WithModelHooks(summaryClient, PluginModelPurpose.Compaction), _sharedBudget, observer);
                    var compactor = new ContextCompactor(budgeted, _settings.Retry.ToOptions(),
                        observer.OnRetry,
                        systemText: () => ComposeCompactionSystem(facts),
                        reportResponse: (response, _) =>
                        {
                            observer.RecordSummary(response.Usage);
                            return Task.CompletedTask;
                        },
                        userText: (conversation, todoText, prior) => ComposeCompactionUser(conversation, todoText, prior, facts),
                        reasoning: summarySelection.ThinkingEffort.ToReasoningOptions(summarySelection.ActiveModel),
                        requireDefaultStructure: RequiresCompactionStructure);
                    var compacted = await compactor.CompactAsync(context, todos.Format(), compactionLimits, token);
                    if (!compacted.Compacted || TokenEstimator.Items(compacted.Transcript) >= TokenEstimator.Items(context))
                    {
                        return new CompactionOutcome(context, CompactionKind.Exhausted);
                    }
                    if (!string.IsNullOrWhiteSpace(compacted.Summary))
                    {
                        // The turn commits only new conversation items, so the
                        // child's record keeps the summary the same way the parent's does.
                        archive.Add(new ChatMessage(ChatRole.System, compacted.Summary));
                    }

                    observer.Compacted();
                    return compacted;
                }
                finally
                {
                    DisposeClient(summaryClient);
                }
            }
            var reasoning = selectedModel.ThinkingEffort.ToReasoningOptions(selectedModel.ActiveModel);
            var acceptsImages = SupportsImageInput(selectedModel, clients.Multimodal);
            var purpose = EffectiveChildPlanMode ? CrystalCode.Plugins.Hooks.PluginModelPurpose.Plan : CrystalCode.Plugins.Hooks.PluginModelPurpose.Work;
            Task<IReadOnlyList<ChatItem>> PrepareAsync(IReadOnlyList<ChatItem> context, CancellationToken token) =>
                _hooks.PrepareModelAsync(purpose, context, images.ToDictionary(pair => pair.Key, pair => pair.Value.MimeType),
                    acceptsImages, token);
            Task ReportAsync(ChatResponse response, CancellationToken token) => _hooks.OnModelResponseAsync(purpose,
                response.Candidates[0].FinishReason, response.Candidates[0].Items, response.Usage,
                images.ToDictionary(pair => pair.Key, pair => pair.Value.MimeType), token).AsTask();
            if (clients.Multimodal is not null)
            {
                var childResources = new TurnResources(_media, images, selectedModel.EffectiveResourceTrim, acceptsImages);
                var multimodalExecutor = new PluginMultimodalExecutor(new HybridMultimodalToolExecutor(executor,
                    ChildMultimodalTools(todos, selectedModel, clients.Multimodal)
                        .Where(tool => allowed.Contains(tool.Definition.Name)), _childPolicy), _hooks);
                var turn = new MultimodalStreamingTurn(clients.Multimodal, multimodalExecutor, limits, childResources,
                    observer, reasoning, CompactAsync, _settings.Retry.ToOptions(), archive.AddRange,
                    PrepareAsync, ReportAsync, _sharedBudget);
                var adapter = new MultimodalChildAgent(clients.Multimodal.Capabilities, turn, observer, items,
                    acceptsImages ? images : new Dictionary<int, ImageAttachment>());
                await adapter.InvokeAsync(agent, invocation, cancellationToken);
            }
            else
            {
                var permitted = new ChildToolExecutor(executor, allowed);
                var turn = new StreamingTurn(clients.Text, new PluginToolExecutor(permitted, _hooks), limits,
                    observer, reasoning, CompactAsync, _settings.Retry.ToOptions(), archive.AddRange,
                    PrepareAsync, ReportAsync, _sharedBudget);
                await new ChildAgent(turn, observer).InvokeAsync(agent, invocation, items, cancellationToken);
            }

            var result = observer.Result;
            return JsonSerializer.Serialize(new
            {
                sessionId = child.Id, status = result?.StopReason.Value ?? "failed",
                output = result?.StopReason == TurnStopReason.Completed
                    ? result.Transcript.OfType<ChatMessage>().LastOrDefault(message => message.Role == ChatRole.Assistant)?.Text
                        ?? "The child returned no final text."
                    : "Child stopped before completion. Inspect its record or continue it using sessionId."
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            observer.Failed(exception);
            return JsonSerializer.Serialize(new { sessionId = child.Id, status = "failed", output = "Child execution failed; inspect its record." });
        }
        finally
        {
            var result = observer.Result;
            var settledUsage = observer.Finish(archive, images, cancellationToken.IsCancellationRequested);
            child = observer.Document;
            lock (_childGate)
            {
                _children.Set(child);
                if (result is not null)
                {
                    lock (_usageGate)
                    {
                        _ledger.RecordChildUsage(result.ModelCallCount + observer.SummaryCalls, result.ToolCallCount, settledUsage);
                    }
                }
                _runningChildren.Remove(child.Id);
            }
            try
            {
                if (result is not null)
                {
                    _usage.UpdateChildUsage(invocation, settledUsage);
                }
                Publish(new ChildSessionChanged(child, invocation));
                SaveSession();
            }
            finally
            {
                if (entered)
                {
                    _childSlots.Release();
                }
            }
        }
    }

    private void ReleaseChildClients()
    {
        lock (_childGate)
        {
            foreach (var clients in _childClients.Values)
            {
                DisposeClient(clients.Text);
                DisposeClient(clients.Multimodal);
            }
            _childClients.Clear();
        }
    }

    private async Task ShowChildAsync(string argument, CancellationToken cancellationToken)
    {
        if (_frontEnd.ChooseChildAsync is null)
        {
            Error("Child inspection is not available in this front end.");
            return;
        }
        if (argument.Trim() == "parent")
        {
            Publish(new ChildViewRequested(null));
            return;
        }
        var children = _children.Snapshot();
        if (children.Count == 0)
        {
            Note("This session has no child sessions.");
            return;
        }
        var id = argument.Trim();
        if (id.Length == 0)
        {
            await _operatorGate.WaitAsync(cancellationToken);
            try
            {
                id = await _frontEnd.ChooseChildAsync(children, cancellationToken);
            }
            finally
            {
                _operatorGate.Release();
            }
            if (id is null)
            {
                return;
            }
        }
        children = _children.Snapshot();
        var matches = children.Where(child => child.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
        {
            Error(matches.Length == 0 ? "No matching child session." : "The child session prefix is ambiguous.");
            return;
        }
        Publish(new ChildSessionChanged(matches[0], Guid.Empty));
        Publish(new ChildViewRequested(matches[0].Id));
    }

    private IReadOnlyList<SlashCompletion> ModeCompletions() =>
    [
        new(ModeCatalog.Plan, "Built-in reads; no edit, write, or bash", [ModeCatalog.Plan]),
        new(ModeCatalog.Work, "Built-in edit, write, shell, and background shell tasks", [ModeCatalog.Work]),
        .. _modes.Definitions.Select(mode => new SlashCompletion(mode.Name, mode.Description, [mode.Name]))
    ];

    private IReadOnlyList<SlashCompletion> ThemeCompletions() =>
    [
        new SlashCompletion("reload", "Reload the current theme", ["reload"]),
        .. ThemeCatalog.Names(_home).Select(name => new SlashCompletion(
            name,
            ThemeCatalog.IsBuiltIn(name) ? "Built-in theme" : "Theme from ~/.crystal/themes",
            [name]))
    ];

    private IReadOnlyList<SlashCompletion> AgentCompletions()
    {
        var catalog = AgentCatalog.Load(_home, _workspace.Root, _settings.Agents with { Enabled = true });
        var commands = new List<SlashCompletion>
        {
            new("on", "Enable child Agents", ["on"]),
            new("off", "Disable child Agents", ["off"]),
            new("default-model", "Show or configure the default Agent model", ["default-model"],
                AgentDefaultModelCompletions(), ArgumentsOptional: true),
            new("concurrency", "Concurrent child sessions", ["concurrency"],
                Enumerable.Range(1, 8).Select(value => new SlashCompletion(value.ToString(), "Child concurrency", [value.ToString()])).ToArray())
        };
        commands.Add(new SlashCompletion("limit", "Set or clear a child run limit", ["limit"],
        [
            new("model-calls", "Model calls for each child run", ["model-calls"], ArgumentsOptional: true),
            new("tool-calls", "Tool calls for each child run", ["tool-calls"], ArgumentsOptional: true),
            new("duration", "Seconds for each child run", ["duration"], ArgumentsOptional: true)
        ]));
        commands.Add(new SlashCompletion("compaction", "Set an Agent's own compaction model", ["compaction"],
            catalog.Definitions.Select(definition => new SlashCompletion(definition.Name, definition.Description, [definition.Name],
            [
                new("model", "Select the compaction model", ["model"], _settings.Catalog.Providers.Keys.Select(provider => new SlashCompletion(provider,
                    "Compaction provider", [provider], _settings.Catalog.GetModelNames(new ProviderName(provider))
                        .Select(model => new SlashCompletion(model, "Compaction model", [model])).ToArray())).ToArray(), ArgumentsOptional: true),
                new("thinking", "Compaction thinking gear", ["thinking"], ArgumentsOptional: true),
                new("context", "Compaction context budget", ["context"], ArgumentsOptional: true),
                new("tier", "Compaction service tier", ["tier"], ArgumentsOptional: true),
                new("speed", "Compaction speed", ["speed"], ArgumentsOptional: true),
                new("clear", "Use the session compaction setting", ["clear"])
            ])).ToArray()));
        foreach (var command in new[] { "model", "thinking", "context", "tier", "speed" })
        {
            var names = new List<SlashCompletion>();
            foreach (var definition in catalog.Definitions)
            {
                IReadOnlyList<SlashCompletion> choices = [];
                try
                {
                    var selected = _childModels.Resolve(definition.Model, _settings, _thinkingEffort);
                    choices = command switch
                    {
                        "model" => _settings.Catalog.Providers.Keys.Select(provider => new SlashCompletion(provider,
                            "Agent provider", [provider], _settings.Catalog.GetModelNames(new ProviderName(provider))
                                .Select(model => new SlashCompletion(model, "Agent model", [model])).ToArray())).ToArray(),
                        "thinking" => ThinkingCompletions.For(selected.ActiveModel),
                        "context" => ContextWindowSelection.Completions(selected.ActiveModel),
                        "tier" => CatalogSlotCompletions.For(selected.ActiveModel.ServiceTiers),
                        "speed" => CatalogSlotCompletions.For(selected.ActiveModel.Speeds),
                        _ => []
                    };
                }
                catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
                {
                    // The Agent stays listed so its invalid model choice can be repaired.
                }
                names.Add(new SlashCompletion(definition.Name, definition.Description, [definition.Name], choices, ArgumentsOptional: true));
            }
            commands.Add(new SlashCompletion(command, "Set or clear Agent " + command, [command], names));
        }
        return commands;
    }

    private IReadOnlyList<SlashCompletion> AgentDefaultModelCompletions()
    {
        var options = new List<SlashCompletion>
        {
            new("on", "Use the configured default Agent model", ["on"]),
            new("off", "Inherit the parent model", ["off"]),
            new("model", "Select the default Agent model", ["model"], _settings.Catalog.Providers.Keys
                .Select(provider => new SlashCompletion(provider, "Provider", [provider],
                    _settings.Catalog.GetModelNames(new ProviderName(provider))
                        .Select(model => new SlashCompletion(model, "Default Agent model", [model])).ToArray())).ToArray())
        };
        ModelSettings? model = null;
        if (_settings.Agents.DefaultModel is { Provider: string providerName, Model: string modelId })
        {
            try
            {
                model = _settings.Catalog.GetModel(new ProviderName(providerName), modelId);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                // A removed selection has no value suggestions until replaced.
            }
        }

        Add("thinking", model is null ? [] : ThinkingCompletions.For(model));
        Add("context", model is null ? [] : ContextWindowSelection.Completions(model));
        Add("tier", model is null ? [] : CatalogSlotCompletions.For(model.ServiceTiers));
        Add("speed", model is null ? [] : CatalogSlotCompletions.For(model.Speeds));

        return options;

        void Add(string name, IReadOnlyList<SlashCompletion> choices)
        {
            var description = model is null ? "Select a default Agent model first" : "Set or clear " + name;
            options.Add(new(name, description, [name], choices, ArgumentsOptional: true));
        }
    }

    private void ChangeAgents(string argument) => RunAgentChange(() => ChangeAgentsCore(argument));

    private void RunAgentChange(Action change)
    {
        try
        {
            change();
            PublishOptions();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException or NotSupportedException
            or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Error(exception.Message);
        }
    }

    private void ShowAgents()
    {
        var catalog = AgentCatalog.Load(_home, _workspace.Root, _settings.Agents with { Enabled = true });
        var blocks = new List<TranscriptDocumentBlock>
        {
            new("keyValues", [],
            [
                ["Agents", _settings.Agents.Enabled ? "On" : "Off"],
                ["Concurrency", _settings.Agents.MaxConcurrent.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                ["Default model", DescribeAgentDefaultModel(_settings.Agents)]
            ], [], 0)
        };
        if (catalog.Definitions.Count > 0)
        {
            var rows = catalog.Definitions
                .Select(agent => (IReadOnlyList<string>)
                [
                    agent.Name,
                    (agent.Model.Provider is null && agent.Model.Model is null
                        ? _settings.Agents.DefaultModelEnabled ? "Default model" : "Inherit"
                        : agent.Model.Provider + "/" + agent.Model.Model)
                    + (agent.Model.Compaction is { Provider: not null, Model: not null } own
                        ? "  ·  Compaction " + own.Provider + "/" + own.Model
                        : string.Empty),
                    agent.Description
                ])
                .ToArray();
            blocks.Add(new("table", ["Name", "Model", "Description"], rows, [], 0));
        }

        if (catalog.Notes.Count > 0)
        {
            blocks.Add(new("list", [], [], [.. catalog.Notes], 0));
        }

        Publish(new DocumentWritten(new TranscriptDocument($"Agents  {catalog.Definitions.Count} defined", blocks)));
    }

    private static string DescribeAgentDefaultModel(AgentSettings agents)
    {
        var state = agents.DefaultModelEnabled ? "On" : "Off (inherits parent)";
        if (agents.DefaultModel is not { Provider: string provider, Model: string model } configured)
        {
            return state + "  ·  Unset";
        }

        var context = configured.Context is int window ? ContextWindowSelection.Format(window) : "default";
        return $"{state}  ·  {provider}/{model}  ·  Thinking {configured.Thinking ?? "default"}"
            + $"  ·  Context {context}  ·  Tier {configured.Tier ?? "unset"}  ·  Speed {configured.Speed ?? "unset"}";
    }

    private void ChangeAgentDefaultModel(IReadOnlyList<string> parts, AgentSettings settings)
    {
        var current = settings.DefaultModel;
        switch (parts[1])
        {
            case "on" or "off" when parts.Count == 2:
                SetAgentDefaultEnabled(parts[1] == "on", current);
                break;
            case "model" when parts.Count == 4:
                SetAgentDefaultModel(new(ProviderName.Parse(parts[2]), parts[3]), settings);
                break;
            case "thinking" or "context" or "tier" or "speed" when parts.Count is 2 or 3:
                SetAgentDefaultTuning(current, parts[1], parts.Count == 3 ? parts[2] : null);
                break;
            default:
                throw new ArgumentException("Use /agents default-model [on|off|model <provider> <model>|thinking|context|tier|speed [value]].", nameof(parts));
        }
    }

    private void SetAgentDefaultEnabled(bool enabled, AgentModelSettings? current)
    {
        if (enabled)
        {
            if (current is null || string.IsNullOrWhiteSpace(current.Provider) || string.IsNullOrWhiteSpace(current.Model))
            {
                throw new InvalidOperationException("Set a default Agent provider and model before turning it on.");
            }

            _ = GetChildClients(_childModels.Resolve(current, _settings, _thinkingEffort));
        }

        SaveSettings(value => value.WithAgents(value.Agents with { DefaultModelEnabled = enabled }));
    }

    private void SetAgentDefaultModel(ModelSelection selection, AgentSettings settings)
    {
        var current = settings.DefaultModel;
        var provider = selection.Provider.Value;
        var model = selection.Model;
        var selected = current is not null && current.Provider == provider && current.Model == model
            ? current : new AgentModelSettings { Provider = provider, Model = model };
        _ = _settings.Catalog.GetModel(selection.Provider, model);
        if (settings.DefaultModelEnabled)
        {
            _ = GetChildClients(_childModels.Resolve(selected, _settings, _thinkingEffort));
        }

        SaveSettings(value => value.WithAgents(value.Agents with { DefaultModel = selected }));
    }

    private void SetAgentDefaultTuning(AgentModelSettings? current, string slot, string? token)
    {
        if (current is not { Provider: string provider, Model: string model })
        {
            throw new InvalidOperationException("Select a default Agent model before changing its tuning.");
        }

        var definition = _settings.Catalog.GetModel(new ProviderName(provider), model);
        var tuning = TuneAgentDefaultModel(current, definition, slot, token);
        SaveSettings(value => value.WithAgents(value.Agents with { DefaultModel = tuning }));
    }

    private void SetAgentsEnabled(bool enabled) =>
        SaveSettings(current => current.WithAgents(current.Agents with { Enabled = enabled }));

    private static AgentModelSettings TuneAgentDefaultModel(AgentModelSettings current, ModelSettings model,
        string slot, string? value)
    {
        switch (slot)
        {
            case "thinking":
                var gear = value is null ? null : ThinkingSelection.Parse(value);
                if (gear is null || gear == ThinkingSelection.Default || ThinkingSelection.ChoicesFor(model).Contains(gear))
                {
                    return current with { Thinking = gear?.Value };
                }
                break;
            case "context":
                if (value is null)
                {
                    return current with { Context = null };
                }
                if (ContextWindowSelection.TryParse(value, out var window) && model.ContextWindows.Contains(window))
                {
                    return current with { Context = window };
                }
                break;
            case "tier" or "speed":
                var tokens = slot == "tier" ? model.ServiceTiers : model.Speeds;
                if (value is null || CatalogToken.IsUnset(value))
                {
                    return slot == "tier" ? current with { Tier = null } : current with { Speed = null };
                }
                if (CatalogToken.TryNormalize(value, out var token) && CatalogSlots.Contains(tokens, token))
                {
                    return slot == "tier" ? current with { Tier = token } : current with { Speed = token };
                }
                break;
            default:
                throw new ArgumentException("Unknown default Agent model setting.", nameof(slot));
        }

        throw new ArgumentException($"This {slot} value is not available for the default Agent model.", nameof(value));
    }

    private bool TryChangeAgentCompaction(IReadOnlyList<string> parts, AgentSettings settings)
    {
        var definition = AgentCatalog.Load(_home, _workspace.Root, settings with { Enabled = true })
            .Definitions.FirstOrDefault(agent => agent.Name == parts[1]);
        if (definition is null)
        {
            Error("Unknown or disabled Agent.");
            return false;
        }

        var kind = parts[2];
        var value = parts.Count > 3 ? parts[3] : null;
        var current = definition.Model.Compaction ?? new AgentModelSettings();
        AgentModelSettings? next;
        switch (kind)
        {
            case "clear" when parts.Count == 3:
                next = null;
                break;
            case "model" when parts.Count is 3 or 5:
                next = parts.Count == 5 ? new AgentModelSettings { Provider = parts[3], Model = parts[4] } : null;
                break;
            case "thinking" or "context" or "tier" or "speed" when parts.Count <= 4:
                if (current.Provider is null || current.Model is null)
                {
                    Error("Select an Agent compaction model first with /agents compaction <name> model <provider> <model>.");
                    return false;
                }

                next = kind switch
                {
                    "thinking" => current with { Thinking = value is null ? null : ThinkingSelection.Parse(value).Value },
                    "context" => current with
                    {
                        Context = value is null ? null : ContextWindowSelection.TryParse(value, out var window)
                            ? window
                            : throw new ArgumentException("Invalid Agent context window.", nameof(parts))
                    },
                    "tier" => current with { Tier = value },
                    _ => current with { Speed = value }
                };
                break;
            default:
                Error("Use /agents compaction <name> model [provider model]|thinking|context|tier|speed [value]|clear.");
                return false;
        }

        if (next is not null)
        {
            HarnessSettings resolved;
            try
            {
                resolved = _childModels.Resolve(next, _settings, _thinkingEffort);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                Error(exception.Message);
                return false;
            }

            if (next.Thinking is string gear && gear != "default"
                && !ThinkingSelection.ChoicesFor(resolved.ActiveModel).Any(choice => choice.Value == gear)
                || next.Context is int budget && !resolved.ActiveModel.ContextWindows.Contains(budget)
                || next.Tier is string tier && !resolved.ActiveModel.ServiceTiers.Contains(tier)
                || next.Speed is string speed && !resolved.ActiveModel.Speeds.Contains(speed))
            {
                Error("This option is not available for the Agent compaction model.");
                return false;
            }
        }

        if (definition.ManifestPath is string path)
        {
            UpdateAgentManifest(path, manifest =>
            {
                if (next is null)
                {
                    manifest.Remove("compaction");
                }
                else
                {
                    manifest["compaction"] = JsonSerializer.SerializeToNode(next, HomeJson.Options);
                }
            });
        }
        else
        {
            SaveSettings(current => current.WithAgents(current.Agents.WithModel(definition.Name, definition.Model with { Compaction = next })));
        }

        return true;
    }

    private void ChangeAgentsCore(string argument)
    {
        var parts = CommandArguments.Split(argument);
        if (parts.Count == 0)
        {
            ShowAgents();
            return;
        }
        if (parts.Count == 1 && parts[0] == "default-model")
        {
            Note("Default Agent model  " + DescribeAgentDefaultModel(_settings.Agents));
            return;
        }
        if (RefuseBusyAgentChange(_turnActive || _compacting))
        {
            return;
        }
        var settings = _settings.Agents;
        if (parts.Count == 1 && parts[0] is "on" or "off")
        {
            SetAgentsEnabled(parts[0] == "on");
        }
        else if (parts[0] == "default-model")
        {
            ChangeAgentDefaultModel(parts, settings);
        }
        else if (parts.Count == 2 && parts[0] == "concurrency" && int.TryParse(parts[1], out var concurrency))
        {
            settings = settings with { MaxConcurrent = concurrency };
            SaveSettings(current => current.WithAgents(current.Agents with { MaxConcurrent = concurrency }));
        }
        else if (parts.Count is 2 or 3 && parts[0] == "limit")
        {
            int? limit = null;
            if (parts.Count == 3)
            {
                limit = int.TryParse(parts[2], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw new ArgumentException("Agent limit must be a non-negative integer.", nameof(argument));
            }
            var limits = settings.Limits.With(parts[1], limit);
            settings = settings with { Limits = limits };
            SaveSettings(current => current.WithAgents(current.Agents with { Limits = limits }));
        }
        else if (parts.Count >= 3 && parts[0] == "compaction")
        {
            if (!TryChangeAgentCompaction(parts, settings))
            {
                return;
            }
        }
        else if (parts.Count >= 2 && parts[0] is "model" or "thinking" or "context" or "tier" or "speed")
        {
            var definition = AgentCatalog.Load(_home, _workspace.Root, settings with { Enabled = true })
                .Definitions.FirstOrDefault(agent => agent.Name == parts[1]);
            if (definition is null)
            {
                Error("Unknown or disabled Agent.");
                return;
            }
            var value = parts.Count > 2 ? parts[2] : null;
            if (parts[0] == "model" && parts.Count is not (2 or 4))
            {
                Error("Use /agents model <name> [provider model].");
                return;
            }
            if (parts[0] != "model" && parts.Count > 3)
            {
                Error("Use /agents <thinking|context|tier|speed> <name> [value].");
                return;
            }
            var model = definition.Model;
            if (parts[0] != "model" && (model.Provider is null || model.Model is null) && value is not null)
            {
                Error("Select an Agent model before setting its model-specific options.");
                return;
            }
            model = parts[0] switch
            {
                "model" => new AgentModelSettings { Provider = value, Model = parts.Count == 4 ? parts[3] : null, Compaction = model.Compaction },
                "thinking" => model with { Thinking = value is null ? null : ThinkingSelection.Parse(value).Value },
                "context" => model with { Context = value is null ? null : ContextWindowSelection.TryParse(value, out var window)
                    ? window : throw new ArgumentException("Invalid Agent context window.", nameof(argument)) },
                "tier" => model with { Tier = value },
                "speed" => model with { Speed = value },
                _ => throw new ArgumentException("Unknown Agent setting.", nameof(argument))
            };
            var resolved = _childModels.Resolve(model, _settings, _thinkingEffort);
            if (parts[0] == "thinking" && value is not null && value != "default"
                && !ThinkingSelection.ChoicesFor(resolved.ActiveModel).Any(gear => gear.Value == model.Thinking))
            {
                Error("This thinking gear is not available for the Agent model.");
                return;
            }
            if (model.Context is int budget && !resolved.ActiveModel.ContextWindows.Contains(budget)
                || model.Tier is string tier && !resolved.ActiveModel.ServiceTiers.Contains(tier)
                || model.Speed is string speed && !resolved.ActiveModel.Speeds.Contains(speed))
            {
                Error("This option is not available for the Agent model.");
                return;
            }
            if (parts[0] == "model" && value is not null)
            {
                _ = GetChildClients(resolved);
            }
            if (definition.ManifestPath is string path)
            {
                UpdateAgentManifest(path, manifest =>
                {
                    manifest[parts[0] == "model" ? "provider" : parts[0]] = parts[0] == "model" ? model.Provider
                        : parts[0] == "context" ? JsonValue.Create(model.Context) : JsonValue.Create(value);
                    if (parts[0] == "model")
                    {
                        manifest["model"] = model.Model;
                        manifest.Remove("thinking");
                        manifest.Remove("context");
                        manifest.Remove("tier");
                        manifest.Remove("speed");
                        manifest["thinking"] = model.Thinking;
                    }
                });
            }
            else
            {
                SaveSettings(current => current.WithAgents(current.Agents.WithModel(definition.Name, model)));
            }
        }
        else
        {
            Error("Use /agents [on|off|default-model|concurrency <1-8>|limit <model-calls|tool-calls|duration> [value]|model <name> [provider model]|thinking|context|tier|speed <name> [value]|compaction <name> model|thinking|context|tier|speed|clear [value]].");
            return;
        }
        RefreshAgentSettings();
    }

    private void RefreshAgentSettings()
    {
        RebuildExecutors();
        RefreshChrome();
        RefreshSlashCommands();
        Note("Agent settings updated.");
    }

    private bool RefuseBusyAgentChange(bool busy)
    {
        if (!busy)
        {
            return false;
        }

        Error("Agent settings cannot change during a turn or compaction.");
        return true;
    }

    private readonly SessionModelClients _models;
    private HarnessSettings _settings;

    // Disk snapshot plus operator edits. Launch overrides stay on _settings
    // unless the operator changes that field. Provider and model from the
    // command line are already on this copy.
    private HarnessSettings _persisted;
    private readonly ISettingsStore _settingsStore;
    private readonly CredentialStore _credentials;
    private readonly PromptStore _promptStore;
    private readonly SessionStore _sessionStore;
    private readonly SessionExporter _exporter;
    private readonly SessionPromptHistory _history;
    private Task _historyNotifications = Task.CompletedTask;
    private ContextCompactor _compactor;
    private readonly PluginRegistry _plugins;
    private readonly EstimatorSelection _startupEstimator;
    private (HarnessSettings? Settings, EstimatorSelection? Resolved) _chromeEstimator;
    private readonly IReadOnlyList<IWebSearchBackend> _builtInSearchBackends;
    private readonly SessionFrontEnd _frontEnd;

    // The front-end prompts wrapped so every operator wait can notify.
    private readonly IApprovalPrompt _approvals;
    private readonly IUserPrompt _questions;
    private readonly IUserPrompt _mcpQuestions;
    private readonly OperatorNotifier _notifier;
    private IDisposable? _turnNotice;
    private TurnStopReason? _lastStop;
    private readonly object _usageGate = new();
    private ProviderUsageLedger _providerUsage;
    private SessionCacheUsage? _savedCacheUsage;
    private readonly SessionReviewContext _reviewContext = new();
    private readonly SessionLedger _ledger = new();
    private ChildSessionStore _children = new();
    private readonly TodoList _todos = new();
    private readonly MessageQueue _queue = new();
    private bool _quitRequested;
    private readonly List<string> _deferredStops = [];
    private readonly GrantStore _grants;
    private readonly WorkspaceTrustStore _trust;
    private readonly CrystalHome _home;
    private readonly MultimodalFileRequests _fileRequests;
    private readonly SkillDiscovery _skillDiscovery;
    private readonly bool _replayOnStart;
    private Workspace _workspace;
    private readonly FileFormatter _formatter;
    private PromptSet _prompts;
    private PromptResolution _promptResolution;
    private SkillCatalog? _skills;
    private ExternalCatalog _external = ExternalCatalog.Empty;
    private McpCatalog _mcp = McpCatalog.Empty;
    private SessionChrome? _publishedChrome;
    private IReadOnlyList<SessionOption>? _publishedOptions;
    private int _compactions;
    private readonly object _mcpGate = new();
    private readonly HashSet<string> _mcpChanged = new(StringComparer.Ordinal);
    private PluginCatalog _loadedPlugins = PluginCatalog.Empty;
    private readonly SemaphoreSlim _syntaxLimiter = new(2, 2);
    private SyntaxService? _syntaxService;
    private bool _syntaxReady;
    private PluginPlaceholderTable _placeholders = PluginPlaceholderTable.Empty;
    private PluginStatusBoard _statusBoard = new(static _ => { }, static _ => { });
    private bool _statusAttached;
    private readonly PluginModelView _modelView;
    private readonly PluginClientView _clientView;
    private PluginHookPipeline _hooks = PluginHookPipeline.Empty;
    private bool _pluginSessionOpen;
    private readonly SessionToolHost _toolHost;
    private readonly BackgroundTaskRegistry _backgroundTasks;
    private ApprovalMode _approval;
    private ThinkingSelection _thinkingEffort;
    private bool _planMode;
    private string? _customMode;
    private ModeCatalog _modes = ModeCatalog.Empty;
    private string? _pendingModeNote;
    // Keep accepting next-turn settings while a pending model waits to save.
    private bool _applyingPendingModel;
    private ModelSelection? _pendingModel;
    private int? _pendingContext;
    private bool _pendingTierSet;
    private string? _pendingTier;
    private bool _pendingSpeedSet;
    private string? _pendingSpeed;
    private ThinkingSelection? _pendingThinking;
    private string? _pendingMode;
    private ApprovalMode? _pendingApproval;
    private WebToolSettings? _pendingWeb;
    private readonly SettingsHostAdapter _settingsHost;
    private readonly ReviewerCommands _reviewers;
    private readonly CompactionCommands _compaction;
    private readonly ResourceModelCommands _resourceModels;
    private readonly TopicCommands _topic;
    private readonly PursueSettingsCommands _pursueSettings;
    private readonly PreferenceCommands _preferences;
    private readonly OperatorSettingsCommands _operator;
    private readonly AccessCommands _access;
    private readonly AsyncLocal<SessionInputCapture?> _inputCapture = new();
    private List<ChatItem> _transcript;
    private readonly SessionArchive _archive = new();
    private readonly ResourceTrimmer _resourceTrimmer = new();
    private readonly SessionResources _media = new();
    private readonly string _entrySource;
    private string? _sessionSource;
    private string? _category;
    private string _sessionId;
    private SessionLock? _sessionLock;
    private DateTimeOffset _sessionCreatedUtc;
    private IToolExecutor _workExecutor = null!;
    private Dictionary<string, (IToolExecutor Text, IMultimodalToolExecutor Image)> _customExecutors = [];
    private IToolExecutor _planExecutor = null!;
    private IMultimodalToolExecutor _workMultimodalExecutor = null!;
    private IMultimodalToolExecutor _planMultimodalExecutor = null!;
    private Task<TurnResult>? _turnTask;
    private Func<CancellationToken, Task<TurnResult>>? _retryFailedRequest;
    private IReadOnlyList<ChatItem>? _retryTranscript;
    private string? _lastFailedUserText;
    private CancellationTokenSource? _turnSource;
    private CancellationTokenSource? _compactSource;
    private CancellationTokenSource? _loadSource;
    private CancellationTokenSource? _signInSource;
    private bool _compacting;
    private bool _turnActive;
    private string? _turnUserText;
    private string? _turnFault;
    private string? _turnFailureSummary;
    private TurnFailureDetails? _turnFailureDetails;
    private readonly SessionRecall _recall = new();
    private readonly TopicNaming _topicNaming;
    private readonly SideQuestionThread _sideQuestions = new();
    private bool _checkpointFailed;

    private CodingSession(
        HarnessSettings settings,
        ISettingsStore settingsStore,
        CredentialStore credentials,
        CrystalHome home,
        Workspace workspace,
        SessionFrontEnd frontEnd,
        PluginRegistry plugins,
        IReadOnlyList<IWebSearchBackend> builtInSearchBackends,
        SessionDocument? resume,
        HarnessSettings? persistedSettings,
        IReadOnlyList<DirectoryAccess>? launchAccess,
        IReadOnlyList<DirectoryAccess>? additionalRoots,
        bool forked,
        SessionSource source,
        SessionLock sessionLock)
    {
        ArgumentNullException.ThrowIfNull(frontEnd);
        ArgumentNullException.ThrowIfNull(frontEnd.Trust);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(credentials);
        _startupEstimator = settings.TokenEstimator;
        _settings = settings;
        _persisted = persistedSettings ?? settings;
        _settingsStore = settingsStore;
        _credentials = credentials;
        _promptStore = new PromptStore(home);
        _sessionStore = new SessionStore(home, settings.SessionStorage);
        _exporter = new SessionExporter(home, _sessionStore);
        _sideQuestions.Changed += OnSideQuestionChanged;
        _topicNaming = new TopicNaming();
        _settingsHost = new SettingsHostAdapter(this);
        _reviewers = new ReviewerCommands(_settingsHost);
        _compaction = new CompactionCommands(_settingsHost);
        _resourceModels = new ResourceModelCommands(_settingsHost);
        _topic = new TopicCommands(_settingsHost, _topicNaming);
        _pursueSettings = new PursueSettingsCommands(_settingsHost);
        _preferences = new PreferenceCommands(_settingsHost);
        _operator = new OperatorSettingsCommands(_settingsHost);
        _access = new AccessCommands(_settingsHost);
        _topicNaming.ActivityChanged += OnTopicActivityChanged;
        _topicNaming.Completed += OnTopicCompleted;
        _history = new SessionPromptHistory(new PromptHistoryStore(home, workspace.Root));
        _workspace = workspace;
        _formatter = new FileFormatter(workspace, () => _settings.Formatter, Note);
        workspace.Formatter = _formatter;
        _plugins = plugins;
        _builtInSearchBackends = builtInSearchBackends;
        _frontEnd = frontEnd;
        _events = new SessionEvents(frontEnd.Observer, _recall);
        _usage = new SessionUsage(_events);
        _childModels = new ChildModels(credentials, _events);
        _notifier = new OperatorNotifier(
            () => _settings.OperatorNotify,
            () => _workspace.Root,
            () => _sessionId ?? string.Empty,
            Note);
        _approvals = new NotifyingApprovalPrompt(frontEnd.Approvals, _notifier);
        _questions = new NotifyingUserPrompt(frontEnd.Questions, _notifier,
            callId => PublishToolEvent(new OperatorInputUnavailable("question", callId)));
        _mcpQuestions = new NotifyingUserPrompt(frontEnd.Questions, _notifier,
            _ => PublishToolEvent(new OperatorInputUnavailable("mcp_elicitation")));
        _approval = settings.Approval;
        _toolHost = new SessionToolHost(
            _workspace,
            home,
            () => _sessionId ?? string.Empty,
            () => _approval.Value);
        _backgroundTasks = new BackgroundTaskRegistry(
            _workspace,
            settings.BackgroundBashTimeoutSeconds,
            Publish);
        frontEnd.BindConfirmedBashStop?.Invoke(_backgroundTasks.StopConfirmedAsync);
        _thinkingEffort = settings.ThinkingEffort;
        _grants = new GrantStore(home);
        _trust = new WorkspaceTrustStore(home);
        _home = home;
        _fileRequests = new MultimodalFileRequests(home.Root,
            (reused, total) => PublishToolEvent(new AttachmentUploadsChanged(reused, total)));
        _providerUsage = new ProviderUsageLedger(sessionLock.Id);
        _events.RestoreMetrics(null, _providerUsage.Activities);
        _modes = ModeCatalog.Load(home, _workspace.Root);
        _skillDiscovery = SkillDiscovery.Create(home);
        _modelView = new PluginModelView(CurrentPluginModel, CurrentPluginReview);
        _clientView = new PluginClientView(
            () => _settings.ApprovalModel.Enabled,
            CreateSideSessionClient,
            CreateSideImageClient,
            CreateSideReviewClient);
        ApplyPlugins(PluginCatalog.Load(_home, _workspace, _settings.Plugins, _toolHost,
            showRawHookNotices: _settings.ShowRawHookNotices));
        var workClient = CreateClient(settings);
        try
        {
            _models = new SessionModelClients(workClient, CreateMultimodalClient(settings));
        }
        catch
        {
            DisposeClient(workClient);
            throw;
        }

        BindCompactor();
        _promptResolution = ResolvePrompts();
        _prompts = _promptResolution.Prompts;
        ReloadSkills();
        _entrySource = source.ToString().ToLowerInvariant();
        _sessionSource = _entrySource;
        _sessionId = sessionLock.Id;
        _sessionLock = sessionLock;
        _sessionCreatedUtc = DateTimeOffset.UtcNow;
        _transcript = [new ChatMessage(ChatRole.System, CurrentSystemText())];
        _replayOnStart = resume is not null;
        if (resume is not null)
        {
            ApplyDocument(resume, forked: forked);
        }
        else
        {
            RecordSessionActivity("created");
            BindReviewConversation();
            RebuildExecutors();
        }

        if (launchAccess is { Count: > 0 })
        {
            ApplyLaunchAccess(launchAccess);
        }
        else if ((resume is null || forked) && additionalRoots is null)
        {
            SeedWorkspaceDefaults();
        }

        if (additionalRoots is not null)
        {
            ReplaceOutsideRoots(additionalRoots, seedDefaults: (resume is null || forked) && launchAccess is not { Count: > 0 });
        }

        if (forked)
        {
            // The branch exists on disk at once, as /fork saves it.
            SaveSession();
        }
    }

    public static CodingSession Create(
        HarnessSettings settings,
        ISettingsStore settingsStore,
        CredentialStore credentials,
        CrystalHome home,
        string workspaceRoot,
        SessionFrontEnd frontEnd,
        PluginRegistry? plugins = null,
        SessionDocument? resume = null,
        HarnessSettings? persistedSettings = null,
        IReadOnlyList<DirectoryAccess>? launchAccess = null,
        IReadOnlyList<DirectoryAccess>? additionalRoots = null,
        bool forked = false,
        IReadOnlyList<IWebSearchBackend>? builtInSearchBackends = null,
        SessionSource source = SessionSource.Terminal)
    {
        if (resume is not null && !DirectoryAccessPolicy.TryValidateSaved(resume.Access, out var error))
        {
            throw new ArgumentException(error, nameof(resume));
        }

        var searchBackends = builtInSearchBackends?.ToArray() ?? [];
        ValidateBuiltInSearchBackends(searchBackends);
        var id = resume?.Id ?? SessionStore.NewId();
        if (!new SessionStore(home).TryLock(id, out var sessionLock))
        {
            throw new InvalidOperationException(SessionResume.InUseMessage(id));
        }

        try
        {
            return new CodingSession(
                settings,
                settingsStore,
                credentials,
                home,
                new Workspace(workspaceRoot),
                frontEnd,
                plugins ?? PluginRegistry.CreateBuiltIn(),
                searchBackends,
                resume,
                persistedSettings,
                launchAccess,
                additionalRoots,
                forked,
                source,
                sessionLock);
        }
        catch
        {
            sessionLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// True while a turn task is running or has finished and not yet been
    /// collected with <see cref="FinishTurnAsync"/>.
    /// </summary>
    public bool AgentsEnabled => _settings.Agents.Enabled;

    public bool TurnActive => _turnActive;

    /// <summary>
    /// The running turn, or null when idle. Await it, then call
    /// <see cref="CompleteTurnAsync"/>.
    /// </summary>
    public Task? TurnTask => _turnTask;

    public bool PlanMode => _planMode;

    /// <summary>
    /// Settings chosen during the running turn or compaction that apply on
    /// the next turn. Chrome carries the same value.
    /// </summary>
    public SessionPendingSettings PendingSettings => CurrentPending();

    /// <summary>
    /// Saved sessions with content, newest first: this workspace's, or every
    /// workspace's with <paramref name="allWorkspaces"/>. The same list as
    /// <c>/sessions</c>, as data.
    /// </summary>
    public IReadOnlyList<SavedSessionInfo> ListSavedSessions(bool allWorkspaces)
    {
        var summaries = _sessionStore.List(allWorkspaces ? null : _workspace.Root);
        var sessions = new List<SavedSessionInfo>(summaries.Count);
        foreach (var summary in summaries)
        {
            var current = string.Equals(summary.Id, _sessionId, StringComparison.Ordinal);
            var open = current || _sessionStore.IsLocked(summary.Id);

            sessions.Add(new SavedSessionInfo(
                summary.Id,
                summary.Workspace,
                summary.Mode ?? (summary.PlanMode ? ModeCatalog.Plan : ModeCatalog.Work),
                summary.CreatedUtc,
                summary.UpdatedUtc,
                summary.UserTurns,
                summary.Preview,
                current,
                open,
                summary.Topic,
                summary.Source ?? "unknown",
                summary.Category.ToString().ToLowerInvariant(),
                summary.DefaultCategory.ToString().ToLowerInvariant()));
        }

        return sessions;
    }

    /// <summary>
    /// Every model the catalog offers, with its declared choices. The same
    /// list <c>/model</c> selects from.
    /// </summary>
    public IReadOnlyList<ModelCatalogEntry> ListModels()
    {
        var models = new List<ModelCatalogEntry>();
        foreach (var providerName in _settings.Catalog.Providers.Keys)
        {
            var name = new ProviderName(providerName);
            foreach (var modelName in _settings.Catalog.GetModelNames(name))
            {
                var definition = _settings.Catalog.GetModelProvider(name, modelName);
                var model = definition.Models[modelName];
                models.Add(new ModelCatalogEntry(
                    providerName,
                    modelName,
                    definition.Protocol.Value,
                    name == _settings.Provider && string.Equals(modelName, _settings.Model, StringComparison.Ordinal),
                    _credentials.TryResolve(definition, out _, out _),
                    model.ContextWindows,
                    model.Thinking,
                    model.ThinkingCanDisable,
                    model.ThinkingEfforts,
                    model.ServiceTiers,
                    model.Speeds,
                    model.ImageInput,
                    model.MaxTokens,
                    definition.Type == ProviderType.Authentication
                        ? ProviderTypeText.Authentication
                        : ProviderTypeText.Default));
            }
        }

        return models;
    }

    /// <summary>
    /// The option catalog front ends draw as settings. The same list
    /// <see cref="SessionOptionsChanged"/> carries.
    /// </summary>
    public IReadOnlyList<SessionOption> ListOptions() =>
        SessionOptionCatalog.Build(
            _settings,
            CurrentModeName(),
            [.. _modes.Definitions.Select(static mode => (mode.Name, mode.Description))],
            _thinkingEffort,
            _approval,
            _promptResolution.PromptSet,
            [PromptSetNames.Default, .. _promptResolution.AvailableSets.Where(static name => name != PromptSetNames.Default)],
            !Volatile.Read(ref _disabledNativeTools).Contains(_settings.Provider),
            EstimatorOption());

    internal async Task<SessionSettingResult> SetOptionAsync(
        string id, string value, bool operationInProgress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var option = ListOptions().FirstOrDefault(option => option.Id == id);
        if (option is null)
        {
            return new(false, "No such option  " + id, InvalidValue: true);
        }

        if (option.FindSelectableValue(value) is null)
        {
            return new(false, "value is not offered for " + option.Name + ".", InvalidValue: true);
        }

        var capture = new SessionInputCapture();
        using var scope = CaptureInput(capture);
        _recall.Close();
        var busy = SettingsBusy || operationInProgress;
        if (IsAgentOption(id))
        {
            if (!RefuseBusyAgentChange(busy))
            {
                SetAgentOption(id, value);
            }
        }
        else if (busy && id is not (
            "mode" or "model" or "thinking" or "context" or "tier" or "speed" or "approval"
            or "approval_thinking" or "extended_thinking" or "estimated_tokens"))
        {
            Error("Finish the current turn before changing " + option.Name + ".");
        }
        else if (id == "model")
        {
            await SelectModelAsync(OptionModel(value), busy, cancellationToken);
        }
        else
        {
            ApplyOption(id, value);
        }

        return new(capture.Pending, capture.Error);
    }

    internal SessionSettingResult SetPursueLimit(string name, int? value, bool operationInProgress)
    {
        if (!_pursueSettings.TrySelectLimit(name, value, out var next, out var error))
        {
            return new(false, error, InvalidValue: true);
        }

        var capture = new SessionInputCapture();
        using var scope = CaptureInput(capture);
        _recall.Close();
        if (SettingsBusy || operationInProgress)
        {
            Error("Finish the current turn before changing pursue limits.");
        }
        else
        {
            _pursueSettings.ApplyLimits(next);
        }

        return new(false, capture.Error);
    }

    private void ApplyOption(string id, string value)
    {
        var enabled = value == SessionOptionCatalog.On;
        switch (id)
        {
            case "mode":
                var busy = ReloadModesIfIdle();
                SelectMode(value, announce: !busy);
                break;
            case "thinking":
                ChangeThinking(value);
                break;
            case "context":
                SelectContext(int.Parse(value, CultureInfo.InvariantCulture));
                break;
            case "tier" or "speed":
                SelectCatalogSlot(serviceTier: id == "tier", value == SessionOptionCatalog.Unset ? null : value);
                break;
            case "approval":
                SelectApproval(ApprovalMode.Parse(value));
                break;
            case "approval_model_enabled" or "extended_approval":
                _reviewers.SetModelEnabled(extended: id == "extended_approval", enabled);
                break;
            case "approval_model" or "extended_model":
                _reviewers.SelectModel(extended: id == "extended_model", OptionModel(value));
                break;
            case "compaction_model_enabled":
                _compaction.SetModelEnabled(enabled);
                break;
            case "compaction_model":
                _compaction.SelectModel(OptionModel(value));
                break;
            case "micro_compaction":
                _compaction.ChangeMicro(enabled);
                break;
            case "topic":
                _topic.ChangeModel(new(TopicArguments.Action.Switch, Enabled: enabled));
                break;
            case "topic_model":
                _topic.ChangeModel(new(TopicArguments.Action.Model), OptionModelOrSession(value));
                break;
            case "pursue_model":
                _pursueSettings.ChangeModel(new(PursueArguments.Action.Model), OptionModelOrSession(value));
                break;
            case "pursue_compaction_model":
                _pursueSettings.ChangeCompaction(new(PursueArguments.Action.Compaction, Number: PursueArguments.CompactionModel),
                    OptionModelOrSession(value));
                break;
            case "prompt_set":
                SelectPromptSet(value);
                break;
            case "estimated_tokens":
                _preferences.SetEstimatedTokens(enabled);
                break;
            case "token_estimator":
                SelectEstimator(ListEstimators().First(choice => choice.ToString() == value));
                break;
            case "native_tools":
                SelectNativeToolsEnabled(enabled);
                break;
            default:
                if (!TrySetResourceModelOption(id, value) && !TrySetModelTuning(id, value))
                {
                    throw new InvalidOperationException("The offered option has no setting operation: " + id);
                }

                break;
        }
    }

    private static bool IsAgentOption(string id) =>
        id == "agents" || id.StartsWith("agent_default_", StringComparison.Ordinal);

    private void SetAgentOption(string id, string value) => RunAgentChange(() =>
    {
        var settings = _settings.Agents;
        switch (id)
        {
            case "agents":
                SetAgentsEnabled(value == SessionOptionCatalog.On);
                break;
            case "agent_default_model_enabled":
                SetAgentDefaultEnabled(value == SessionOptionCatalog.On, settings.DefaultModel);
                break;
            case "agent_default_model":
                SetAgentDefaultModel(OptionModel(value), settings);
                break;
            default:
                SetAgentDefaultTuning(settings.DefaultModel, id["agent_default_".Length..], value);
                break;
        }

        RefreshAgentSettings();
    });

    private bool TrySetResourceModelOption(string id, string value)
    {
        var separator = id.IndexOf('_');
        if (separator < 0 || !ResourceKinds.TryParse(id[..separator], out var kind))
        {
            return false;
        }

        switch (id[(separator + 1)..])
        {
            case "model_enabled":
                _resourceModels.ChangeModel(new(ResourceModelArguments.Action.Switch, kind, Enabled: value == SessionOptionCatalog.On));
                return true;
            case "model":
                _resourceModels.ChangeModel(new(ResourceModelArguments.Action.Model, kind), OptionModel(value));
                return true;
            default:
                return false;
        }
    }

    private bool TrySetModelTuning(string id, string value)
    {
        var separator = id.LastIndexOf('_');
        if (separator < 0)
        {
            return false;
        }

        var target = id[..separator];
        var field = id[(separator + 1)..];
        var slot = field switch
        {
            "tier" => new ApprovalSlotArguments.Request(SideModelSlot.ServiceTier, value),
            "speed" => new ApprovalSlotArguments.Request(SideModelSlot.Speed, value),
            "context" => new ApprovalSlotArguments.Request(SideModelSlot.Context, value),
            _ => (ApprovalSlotArguments.Request?)null
        };
        if (field != "thinking" && slot is null)
        {
            return false;
        }

        switch (target)
        {
            case "approval" or "extended":
                var extended = target == "extended";
                if (slot is { } reviewerSlot)
                {
                    _reviewers.ChangeSlot(extended, reviewerSlot);
                }
                else
                {
                    _reviewers.ChangeThinking(extended, value);
                }

                return true;
            case "compaction":
                if (slot is { } compactionSlot)
                {
                    _compaction.ChangeSlot(compactionSlot);
                }
                else
                {
                    _compaction.ChangeThinking(new(value));
                }

                return true;
            case "topic":
                _topic.ChangeModel(slot is { } topicSlot
                    ? new(TopicArguments.Action.Slot, Slot: topicSlot)
                    : new(TopicArguments.Action.Thinking, Value: value));
                return true;
            case "pursue":
                _pursueSettings.ChangeModel(slot is { } pursueSlot
                    ? new(PursueArguments.Action.Slot, Slot: pursueSlot)
                    : new(PursueArguments.Action.Thinking, Value: value));
                return true;
            case "pursue_compaction":
                _pursueSettings.ChangeCompaction(slot is { } pursueCompactionSlot
                    ? new(PursueArguments.Action.Compaction, Slot: pursueCompactionSlot, Number: PursueArguments.CompactionSlot)
                    : new(PursueArguments.Action.Compaction, Value: value, Number: PursueArguments.CompactionThinking));
                return true;
            default:
                if (!ResourceKinds.TryParse(target, out var kind))
                {
                    return false;
                }

                _resourceModels.ChangeModel(slot is { } resourceSlot
                    ? new(ResourceModelArguments.Action.Slot, kind, Slot: resourceSlot)
                    : new(ResourceModelArguments.Action.Thinking, kind, Value: value));
                return true;
        }
    }

    private static ModelSelection? OptionModelOrSession(string value) =>
        value == SessionOptionCatalog.SessionModel ? null : OptionModel(value);

    private static ModelSelection OptionModel(string value)
    {
        // The first slash separates the provider from the opaque, catalog-validated model id.
        var separator = value.IndexOf('/');
        return new(new ProviderName(value[..separator]), value[(separator + 1)..]);
    }

    /// <summary>The child Agent settings and definitions <c>/agents</c> lists.</summary>
    public AgentCatalogReport ListAgents()
    {
        var catalog = AgentCatalog.Load(_home, _workspace.Root, _settings.Agents with { Enabled = true });
        var limits = _settings.Agents.Limits;
        return new AgentCatalogReport(
            _settings.Agents.Enabled,
            _settings.Agents.MaxConcurrent,
            limits.MaximumModelCalls,
            limits.MaximumToolCalls,
            limits.MaximumDurationSeconds,
            [.. catalog.Definitions.Select(static agent => new AgentCatalogEntry(
                agent.Name,
                agent.Description,
                agent.ManifestPath is not null,
                agent.Model.Provider,
                agent.Model.Model,
                agent.Model.Thinking,
                agent.Model.Context,
                agent.Model.Tier,
                agent.Model.Speed,
                agent.Tools))],
            catalog.Notes);
    }

    /// <summary>The skills <c>/skills</c> lists, without their bodies.</summary>
    public SkillCatalogReport ListSkills()
    {
        if (!_settings.Skills || _skills is null)
        {
            return new SkillCatalogReport(_settings.Skills, []);
        }

        var root = _workspace.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return new SkillCatalogReport(
            true,
            [.. _skills.Items.Select(skill => new SkillCatalogEntry(
                skill.Name,
                skill.Description,
                skill.Location.StartsWith(root, StringComparison.Ordinal) ? "project" : "home",
                skill.Location))]);
    }

    /// <summary>
    /// Every configured MCP server, as <c>/mcp list</c> shows them, merged
    /// with the connection state and tool names of the ones connected. A
    /// disabled, replaced, or invalid server stays listed so a front end can
    /// turn it back on. Front-end session servers follow the configured ones.
    /// </summary>
    public McpCatalogReport ListMcp()
    {
        var tools = _mcp.Tools.ToLookup(static tool => tool.ServerName, StringComparer.Ordinal);
        var connected = _mcp.Servers;
        var sessionNames = connected
            .Where(static server => server.Source == McpServerSource.Session)
            .Select(static server => server.Name)
            .ToHashSet(StringComparer.Ordinal);
        var servers = new List<McpServerReport>();
        foreach (var entry in McpInventory.List(_home, _workspace.Root))
        {
            var effective = entry.Effective && !sessionNames.Contains(entry.Name);
            var live = effective
                ? connected.FirstOrDefault(server => server.Source == entry.Source
                    && string.Equals(server.Name, entry.Name, StringComparison.Ordinal))
                : null;
            var status = live is not null ? StatusWord(live.Status)
                : entry.Transport is null ? "invalid"
                : !effective ? "replaced"
                : entry.Enabled == false ? "disabled"
                : StatusWord(McpConnectionStatus.Disconnected);
            servers.Add(new McpServerReport(
                entry.Name,
                SourceWord(entry.Source),
                entry.Transport is null ? string.Empty : McpInventory.Transport(entry.Transport),
                status,
                live is null ? [] : [.. tools[live.Name].Select(static tool => tool.ModelName)],
                live?.Error ?? entry.Error,
                entry.Enabled == true,
                effective));
        }

        foreach (var server in connected.Where(static server => server.Source == McpServerSource.Session))
        {
            servers.Add(new McpServerReport(
                server.Name,
                SourceWord(server.Source),
                McpInventory.Transport(server.Transport),
                StatusWord(server.Status),
                [.. tools[server.Name].Select(static tool => tool.ModelName)],
                server.Error));
        }

        return new McpCatalogReport(_settings.Mcp, servers, _mcp.Notes);

        static string SourceWord(McpServerSource source) => source.ToString().ToLowerInvariant();

        static string StatusWord(McpConnectionStatus status) => status.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Every plugin found in the Home and Project trees, and whether it is
    /// active in this session. The same list <c>/plugins</c> prints.
    /// </summary>
    public PluginCatalogReport ListPlugins()
    {
        var plugins = new List<PluginCatalogEntry>();
        foreach (var entry in PluginInventory.List(_home, _workspace.Root))
        {
            var loaded = _loadedPlugins.Plugins.FirstOrDefault(plugin =>
                plugin.Source == entry.Source
                && ExternalToolNames.OverlayComparer.Equals(plugin.DirectoryName, entry.DirectoryName));
            var failure = _loadedPlugins.Failures.FirstOrDefault(item =>
                item.Source == entry.Source
                && ExternalToolNames.OverlayComparer.Equals(item.DirectoryName, entry.DirectoryName));
            plugins.Add(new PluginCatalogEntry(
                entry.DirectoryName,
                entry.Source == PluginSource.Home ? "home" : "project",
                loaded?.Name,
                entry.Enabled,
                entry.Effective,
                loaded is not null,
                loaded?.Tools ?? 0,
                loaded?.Commands ?? 0,
                loaded?.Hooks ?? 0,
                failure?.Error ?? entry.Error));
        }

        return new PluginCatalogReport(_settings.Plugins, plugins, _loadedPlugins.Notes);
    }

    /// <summary>Reads transient output tails for running Bash commands.</summary>
    public IReadOnlyList<BashPreview> ListBashPreviews(bool includeBackground = true) =>
        _backgroundTasks.Previews(includeBackground);

    /// <summary>The session's background Bash tasks, newest first. They are not persisted.</summary>
    public IReadOnlyList<BackgroundTaskSnapshot> ListBackgroundTasks() => _backgroundTasks.List();

    /// <summary>
    /// Reads a background task's bounded log from <paramref name="offset"/>.
    /// False, with the reason in the log text, for an unknown task, an
    /// expired offset, or a limit outside the host bound.
    /// </summary>
    public bool TryReadBackgroundTaskLog(string taskId, int offset, int limit, out BackgroundTaskLog log) =>
        _backgroundTasks.TryReadLogs(taskId, offset, limit, out log);

    /// <summary>
    /// The active custom mode name, or null while Plan or Work is active.
    /// </summary>
    public string? CustomMode => _customMode;

    /// <summary>
    /// Id of the saved session file. It stays stable for this process.
    /// </summary>
    public string SessionId => _sessionId;

    /// <summary>
    /// Loads prompt history, publishes the opening state, and loads operator
    /// tools. Call once, after the front end is ready to receive events.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Publish(await _history.LoadAsync(cancellationToken));
        PublishPreferences();
        RefreshSlashCommands();
        _publishedChrome = CurrentChrome();
        Publish(new SessionStarted(_publishedChrome));
        if (_replayOnStart)
        {
            PresentResume();
        }
        else
        {
            PublishCacheUsage();
        }

        WritePromptNotes();
        foreach (var note in _modes.Notes)
        {
            Note(note);
        }

        FlushModeNote();
        if (_settings.ShowPromptStartupNotices
            && !string.IsNullOrWhiteSpace(CurrentPromptStatus()))
        {
            Note("Prompt set  " + _promptResolution.PromptSet);
        }

        var attachmentStatus = PromptAttachmentReport.ActiveSummary(_promptResolution);
        if (_settings.ShowPromptStartupNotices && attachmentStatus.Length > 0)
        {
            Note("Prompt attachments  " + attachmentStatus);
        }

        var disabledTools = BuiltInToolSelection.OperatorNote(
            BuiltInToolSelection.Merge(
                _settings.DisabledBuiltInTools.Plan,
                _settings.DisabledBuiltInTools.Work));
        if (disabledTools.Length > 0)
        {
            Note(disabledTools);
        }

        await ReloadExternalToolsAsync(cancellationToken);
        await ReloadMcpAsync(cancellationToken);
        PublishPluginEnvironment();
        RebuildExecutors();
        ReplaceLiveSystem();
        WritePluginNotes();
        WriteExternalNotes();
        // The menu was first published before any server connected.
        RefreshSlashCommands();
        await OpenPluginSessionAsync(cancellationToken);
        ShowTodos();
        ShowPursue();
    }

    /// <summary>
    /// Handles one submitted prompt: a slash command, a follow-up while a turn
    /// runs, or the start of a turn. Empty text while a turn runs interrupts
    /// when a follow-up is queued, and is ignored otherwise.
    /// A running turn or compaction accepts only commands supported by the
    /// busy input path.
    /// Returns true when the operator asked to quit.
    /// </summary>
    public async Task<bool> SubmitAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ClearTurnNotice();
        try
        {
            if (await SubmitCoreAsync(text, cancellationToken))
            {
                ClearDeferredStops();
                return true;
            }

            return await DrainDeferredStopAsync(cancellationToken);
        }
        finally
        {
            await FlushPromptHistoryAsync();
        }
    }

    /// <summary>Submits ordered prompt parts without interpreting text as commands or attachment markers.</summary>
    public async Task<bool> SubmitAsync(SessionContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ClearTurnNotice();
        if (content.IsEmpty)
        {
            return false;
        }

        if (!content.Attachments.Any())
        {
            await SavePromptHistoryAsync(content.Text, cancellationToken);
        }

        if (_turnActive || _compacting)
        {
            Enqueue(content);
            return false;
        }

        if (PrepareSubmittedDraft(content, requireOwnedImages: true))
        {
            await StartTurnAsync(content, cancellationToken, attachPendingImages: false);
        }

        return await DrainDeferredStopAsync(cancellationToken);
    }

    /// <summary>Submits a composer draft and reports whether its attachments were accepted.</summary>
    public async Task<SessionInputResult> SubmitDraftAsync(
        SessionContent draft,
        bool queueOnly,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        cancellationToken.ThrowIfCancellationRequested();
        var capture = new SessionInputCapture();
        using var scope = CaptureInput(capture);
        var quit = false;
        if (queueOnly)
        {
            if (!draft.Attachments.Any())
            {
                RememberPrompt(draft.Text);
            }

            Enqueue(draft);
        }
        else
        {
            quit = await SubmitAsync(draft, cancellationToken);
        }

        return new SessionInputResult(TurnActive, quit, capture.Error, capture.Pending) { Queued = capture.Queued };
    }

    internal void Enqueue(SessionContent content)
    {
        if (!content.IsEmpty && PrepareSubmittedDraft(content, forQueue: true, requireOwnedImages: true))
        {
            QueueFollowUp(content);
        }
    }

    private async Task<bool> SubmitCoreAsync(string text, CancellationToken cancellationToken)
    {
        var input = text.Trim();
        if (!OverriddenByPlugin(input)
            && SessionCommand.TryParse(input, out var quick)
            && quick.Verb == SessionVerb.Quick)
        {
            await HandleQuickAsync(quick.Argument, queueOnly: false, cancellationToken);
            return false;
        }

        await SavePromptHistoryAsync(text, cancellationToken);
        if (RefuseBusyCommand(input))
        {
            return false;
        }

        if (QuitDuringCompaction(input))
        {
            if (_turnActive)
            {
                _turnSource?.Cancel();
                await FinishTurnAsync(cancellationToken);
            }
            else
            {
                _quitRequested = true;
                TryInterrupt();
            }

            return true;
        }

        if (_turnActive || _compacting)
        {
            if (input.Length > 0)
            {
                if (!_compacting && !OverriddenByPlugin(input) && StopsBusyTurn(input))
                {
                    _turnSource?.Cancel();
                    await FinishTurnAsync(cancellationToken);
                }

                var busy = await TryHandleCommandAsync(input, cancellationToken);
                if (busy.Handled)
                {
                    return busy.Exit;
                }

                AcceptQueuedInput(input, remember: false);
                return false;
            }

            ReleaseQueuedFollowUp();
            return false;
        }

        if (input.Length == 0)
        {
            return false;
        }

        var command = await TryHandleCommandAsync(input, cancellationToken);
        if (command.Handled)
        {
            return command.Exit;
        }

        var content = SessionContent.Legacy(input);
        if (PrepareSubmittedDraft(content))
        {
            await StartTurnAsync(content, cancellationToken);
        }

        return false;
    }

    /// <summary>
    /// Sends a text-only template without parsing commands or consuming the unsent draft.
    /// A pump queues instead of starting a concurrent turn during other session work.
    /// </summary>
    public async Task SubmitQuickPromptAsync(
        string text,
        bool queueOnly,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var error = QuickPromptStore.ValidateText(text);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(text));
        }

        await SavePromptHistoryAsync(text, cancellationToken);
        ClearTurnNotice();
        if (_turnActive || queueOnly)
        {
            QueueFollowUp(SessionContent.Literal(text), quickPrompt: true);
            return;
        }

        await StartTurnAsync(SessionContent.Literal(text), cancellationToken, attachPendingImages: false);
    }

    private async Task HandleQuickAsync(string argument, bool queueOnly, CancellationToken cancellationToken)
    {
        _recall.Close();
        var space = argument.IndexOf(' ');
        var action = space < 0 ? argument : argument[..space];
        var name = space < 0 ? string.Empty : argument[(space + 1)..].Trim();
        var list = argument.Length == 0 || string.Equals(argument, "list", StringComparison.OrdinalIgnoreCase);
        if (!list && (!string.Equals(action, "send", StringComparison.OrdinalIgnoreCase) || name.Length == 0))
        {
            Error("Usage: /quick list or /quick send <name>.");
            return;
        }

        var catalog = await new QuickPromptStore(_home).LoadAsync(cancellationToken);
        if (list)
        {
            var rows = catalog.Entries.Select(entry => (IReadOnlyList<string>)
                [entry.Name, entry.Error ?? "Available"]).ToArray();
            var blocks = new List<TranscriptDocumentBlock>
            {
                new("keyValues", [], [["Directory", catalog.Directory]], [], 0)
            };
            if (rows.Length > 0)
            {
                blocks.Add(new("table", ["Name", "Status"], rows, [], 0));
            }
            else
            {
                blocks.Add(new("list", [], [], ["No quick prompts found."], 0));
            }

            if (catalog.Error is not null)
            {
                blocks.Add(new("list", [], [], [catalog.Error], 0));
            }

            Publish(new DocumentWritten(new TranscriptDocument("Quick prompts", blocks)));
            return;
        }

        var prompt = catalog.Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal));
        if (prompt is null)
        {
            Error(catalog.Error ?? $"Quick prompt '{name}' was not found.");
            return;
        }

        if (prompt.Error is not null)
        {
            Error($"Quick prompt '{name}' is unavailable: {prompt.Error}");
            return;
        }

        await SubmitQuickPromptAsync(prompt.Text, queueOnly || _compacting, cancellationToken);
    }

    /// <summary>
    /// Collects a finished turn, then starts the queued follow-up if any.
    /// Returns true when the operator asked to quit while that work ran.
    /// </summary>
    public async Task<bool> CompleteTurnAsync(CancellationToken cancellationToken)
    {
        _lastStop = null;
        try
        {
            await FinishTurnAsync(cancellationToken);
            if (ConsumeQuit())
            {
                ClearDeferredStops();
                return true;
            }

            if (await DrainDeferredStopAsync(cancellationToken))
            {
                return true;
            }

            await ApplyMcpToolChangesAsync(cancellationToken);
            await StartTurnIfQueuedAsync(cancellationToken);
            if (ConsumeQuit())
            {
                ClearDeferredStops();
                return true;
            }

            if (await DrainDeferredStopAsync(cancellationToken))
            {
                return true;
            }

            NoticeTurnFinished();
            return false;
        }
        finally
        {
            await FlushPromptHistoryAsync();
        }
    }

    /// <summary>
    /// The session is idle and waits for the next prompt. An interrupted turn
    /// is the operator's own action, so it does not notify.
    /// </summary>
    private void NoticeTurnFinished()
    {
        if (_turnActive || _lastStop is null || _lastStop == TurnStopReason.Interrupted)
        {
            return;
        }

        ClearTurnNotice();
        _turnNotice = _notifier.Begin(new OperatorNotice(
            OperatorNotifyEvent.Turn,
            "Turn finished: " + _lastStop.Value,
            [new("STOP", _lastStop.Value)]));
    }

    private void ClearTurnNotice()
    {
        Interlocked.Exchange(ref _turnNotice, null)?.Dispose();
    }

    /// <summary>
    /// Marks the events published on this async flow as produced by
    /// <paramref name="origin"/>, a client id chosen by a front end that serves
    /// several clients, until the returned scope is disposed. Draft images
    /// attached in the scope belong to that origin, and only that origin's
    /// draft edits can discard them. A turn, a child invocation, and a queued
    /// follow-up turn never inherit the origin; their events have none.
    /// A queued item retains the origin for retracting its submitted text.
    /// </summary>
    public IDisposable BeginOrigin(string? origin) => _events.BeginOrigin(origin);

    /// <summary>The origin of the current async flow, or null.</summary>
    public string? CurrentOrigin => _events.CurrentOrigin;

    /// <summary>
    /// Cancels the running turn, compaction, or a plain tool or plugin
    /// reload. Returns false when there is nothing to cancel.
    /// </summary>
    public bool TryInterrupt()
    {
        // A sign-in waiting on the operator or the browser is the topmost thing on screen.
        if (CancelSignIn())
        {
            return true;
        }

        if (_turnActive && _turnSource is not null)
        {
            _turnSource.Cancel();
            return true;
        }

        if (_compactSource is not null)
        {
            _compactSource.Cancel();
            return true;
        }

        if (Volatile.Read(ref _loadSource) is { } load)
        {
            try
            {
                load.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                // The load finished between the read and the cancel.
            }
        }

        return false;
    }

    /// <summary>
    /// True after <see cref="TryRecall"/> accepts a message and before that
    /// turn has been collected. A second Ctrl+C in that gap must not exit.
    /// </summary>
    public bool RecallPending => _recall.Pending;

    /// <summary>
    /// Cancels a turn that has not shown model output and, when the turn is
    /// collected, removes that user message. Returns false when the message
    /// must stay: the model has already produced output, a follow-up is
    /// queued, or a trusted attachment is no longer held.
    /// </summary>
    public bool TryRecall(string? draftOrigin = null) => _recall.TryCancel(_queue, _media, draftOrigin);

    /// <summary>
    /// Takes the most recently queued follow-up back out of the queue so the
    /// caller can return it to its composer. Returns false when nothing is
    /// queued. Ctrl+C tries this before it interrupts.
    /// </summary>
    public bool TryRetractQueued(out string text) => TryRetractQueued(out text, out _);

    /// <summary>
    /// Takes the newest queued follow-up and returns its submission origin
    /// so a front end can end its pending request.
    /// </summary>
    public bool TryRetractQueued(out string text, out string? origin)
    {
        var retracted = TryRetractQueuedContent(out var content, out origin);
        text = content?.ToLegacyText() ?? string.Empty;
        return retracted;
    }

    /// <summary>Returns the newest queued follow-up with its original attachment positions.</summary>
    public bool TryRetractQueuedContent(out SessionContent? content, out string? origin, bool transferToCurrentOrigin = false)
    {
        var removed = _queue.RetractLast();
        content = removed?.Content;
        origin = removed?.Origin;
        if (content is null)
        {
            return false;
        }

        _media.Unqueue(content);
        if (transferToCurrentOrigin && origin != CurrentOrigin)
        {
            TryTransferDraftAttachments(content, origin);
        }

        ShowQueue();
        return true;
    }

    private void PublishRecallIfStripped()
    {
        if (_recall.Collect(_transcript, _archive, _media) is { } recalled)
        {
            Publish(recalled);
        }
    }

    private static bool IsVisibleModelOutput(ChatStreamEvent streamEvent) =>
        streamEvent switch
        {
            ChatTextDelta text => text.Text.Length > 0,
            ChatReasoningTextDelta reasoning => reasoning.Text.Length > 0,
            ChatToolCallDelta => true,
            _ => false
        };

    /// <summary>
    /// Switches between Plan and Work, replaces the live system message, and
    /// returns whether Plan is now active. From a custom mode it enters Plan.
    /// While a turn or compaction runs, the switch is recorded for the next
    /// turn and the active mode is returned.
    /// </summary>
    public bool TogglePlan()
    {
        if (SettingsBusy)
        {
            var plan = ProspectiveModeName().Equals(ModeCatalog.Plan, StringComparison.OrdinalIgnoreCase);
            DeferMode(plan ? ModeCatalog.Work : ModeCatalog.Plan);
            return _planMode;
        }

        _planMode = !_planMode;
        _customMode = null;
        ReplaceLiveSystem();
        RefreshChrome();
        return _planMode;
    }

    /// <summary>
    /// Moves forward through Work, Plan, and enabled custom modes by name.
    /// Returns whether Plan is active.
    /// </summary>
    public bool CycleMode() => CycleMode(backward: false);

    /// <summary>
    /// Moves through the mode order in the requested direction. During a turn
    /// or compaction, starts from the pending selection and records the result
    /// for the next turn. Returns whether Plan is active.
    /// </summary>
    public bool CycleMode(bool backward)
    {
        var order = ModeOrder();
        var current = ProspectiveModeName();
        var index = order.FindIndex(name => name.Equals(current, StringComparison.OrdinalIgnoreCase));
        var step = backward ? -1 : 1;
        var next = index < 0 ? order[0] : order[(index + step + order.Count) % order.Count];
        if (SettingsBusy)
        {
            DeferMode(next);
            return _planMode;
        }

        ApplyMode(next);
        return _planMode;
    }

    /// <summary>
    /// Selects Plan, Work, or an enabled custom mode by name. Returns false
    /// with an operator-facing error when the name is unavailable. While a
    /// turn or compaction runs, the choice applies on the next turn.
    /// </summary>
    public bool TrySetMode(string name, out string error)
    {
        ArgumentNullException.ThrowIfNull(name);
        error = string.Empty;
        var requested = name.Trim();
        if (requested.Equals(ModeCatalog.Plan, StringComparison.OrdinalIgnoreCase)
            || requested.Equals(ModeCatalog.Work, StringComparison.OrdinalIgnoreCase)
            || _modes.Find(requested) is not null)
        {
            if (SettingsBusy)
            {
                DeferMode(requested);
                return true;
            }

            ApplyMode(requested);
            return true;
        }

        error = "Mode not found or not enabled  " + requested;
        return false;
    }

    /// <summary>Sets an operator title on an idle session and publishes the new title.</summary>
    public bool TrySetTitle(string title, out string error)
    {
        if (SessionTopic.Normalize(title) is not { } normalized)
        {
            error = "The session title must contain text.";
            return false;
        }

        if (SettingsBusy)
        {
            error = "The session cannot be renamed during a turn or compaction.";
            return false;
        }

        if (!HasConversation())
        {
            error = "The session cannot be renamed before it has a conversation to save.";
            return false;
        }

        _topic.SetTitle(normalized);
        error = string.Empty;
        return true;
    }

    private bool SettingsBusy => _turnActive || _compacting || _applyingPendingModel;

    private string ProspectiveModeName() => _pendingMode ?? CurrentModeName();

    private string CanonicalModeName(string name) =>
        _modes.Find(name)?.Name
        ?? (name.Equals(ModeCatalog.Plan, StringComparison.OrdinalIgnoreCase) ? ModeCatalog.Plan : ModeCatalog.Work);

    private static string ModeNameLabel(string name) =>
        name == ModeCatalog.Plan ? "Plan" : name == ModeCatalog.Work ? "Work" : name;

    private void DeferMode(string name)
    {
        var canonical = CanonicalModeName(name);
        if (canonical.Equals(CurrentModeName(), StringComparison.Ordinal))
        {
            _pendingMode = null;
            KeepActive("Mode  " + ModeNameLabel(canonical));
            return;
        }

        _pendingMode = canonical;
        Deferred("Mode  " + ModeNameLabel(canonical));
    }

    /// <summary>A command named the active value, so its pending value is dropped.</summary>
    private void KeepActive(string note)
    {
        RefreshChrome();
        Note(note);
    }

    /// <summary>Records that the input chose a setting for the next turn.</summary>
    private void Deferred(string note)
    {
        _inputCapture.Value?.Defer();
        RefreshChrome();
        Note(note + "  Applies next turn");
    }

    /// <summary>
    /// The settings the next turn starts with: the active ones with the
    /// pending model, context, tier, and speed applied.
    /// </summary>
    private HarnessSettings ProspectiveSettings()
    {
        var next = _settings;
        if (_pendingModel is { } model)
        {
            next = next.WithSelection(model.Provider, model.Model);
        }

        if (_pendingContext is int window)
        {
            next = next.WithContextWindow(next.Provider, next.Model, window);
        }

        if (_pendingTierSet)
        {
            next = next.WithTier(next.Provider, next.Model, _pendingTier);
        }

        if (_pendingSpeedSet)
        {
            next = next.WithSpeed(next.Provider, next.Model, _pendingSpeed);
        }

        return next;
    }

    private void ClearPendingModelSlots()
    {
        _pendingContext = null;
        _pendingTierSet = false;
        _pendingTier = null;
        _pendingSpeedSet = false;
        _pendingSpeed = null;
    }

    private SessionPendingSettings CurrentPending()
    {
        var reviewers = _reviewers.Pending;
        return new(
            _pendingModel?.Provider.Value,
            _pendingModel?.Model,
            _pendingContext,
            _pendingTierSet ? _pendingTier ?? SessionPendingSettings.Unset : null,
            _pendingSpeedSet ? _pendingSpeed ?? SessionPendingSettings.Unset : null,
            _pendingThinking?.Value,
            _pendingMode,
            _pendingApproval?.Value,
            reviewers.ApprovalThinking?.Value,
            reviewers.ExtendedThinking?.Value,
            reviewers.ExtendedTrigger?.Value,
            reviewers.ExtendedPrimary,
            _pendingWeb is null
                ? null
                : new PendingWebTools(
                    _pendingWeb.Enabled,
                    _pendingWeb.Provider,
                    _pendingWeb.Fallback,
                    _pendingWeb.FallbackOrder));
    }

    /// <summary>
    /// Applies the settings chosen during the turn or compaction that just
    /// ended, in a fixed order. A value that no longer applies writes an error
    /// and the rest still apply. The errors belong to no submitted input.
    /// </summary>
    private async Task ApplyPendingSettingsAsync(CancellationToken cancellationToken)
    {
        if (SettingsBusy || CurrentPending().IsEmpty)
        {
            return;
        }

        // The values were chosen earlier, perhaps by another client, so what
        // applying them writes goes to everyone and fails no current request.
        var capture = _inputCapture.Value;
        _inputCapture.Value = null;
        using var origin = BeginOrigin(null);
        try
        {
            _applyingPendingModel = true;
            try
            {
                while (_pendingModel is { } model)
                {
                    await ApplyModelAsync(model, cancellationToken);
                    // Cancellation leaves the choice pending. If the input pump
                    // recorded another model, apply it before using its slots.
                    Interlocked.CompareExchange(ref _pendingModel, null, model);
                }
            }
            finally
            {
                _applyingPendingModel = false;
            }

            var context = _pendingContext;
            var tierSet = _pendingTierSet;
            var tier = _pendingTier;
            var speedSet = _pendingSpeedSet;
            var speed = _pendingSpeed;
            var thinking = _pendingThinking;
            var mode = _pendingMode;
            var approval = _pendingApproval;
            var web = _pendingWeb;
            var reviewerPending = _reviewers.TakePending();
            _pendingWeb = null;
            ClearPendingModelSlots();
            _pendingThinking = null;
            _pendingMode = null;
            _pendingApproval = null;

            if (context is int window)
            {
                SelectContext(window);
            }

            if (tierSet)
            {
                ApplyCatalogSlot(serviceTier: true, tier);
            }

            if (speedSet)
            {
                ApplyCatalogSlot(serviceTier: false, speed);
            }

            if (thinking is not null)
            {
                ChangeThinking(thinking.Value);
            }

            if (mode is not null)
            {
                SelectMode(mode, announce: true);
            }

            if (approval is not null)
            {
                SelectApproval(approval);
            }

            if (web is not null)
            {
                ApplyWebTools(web);
            }

            _reviewers.ApplyPending(reviewerPending);

            RefreshChrome();
        }
        finally
        {
            _inputCapture.Value = capture;
        }
    }

    /// <summary>
    /// Collects what one submitted input did on this async flow until the
    /// returned scope is disposed. <see cref="SessionRunner"/> reports it.
    /// </summary>
    internal IDisposable CaptureInput(SessionInputCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var previous = _inputCapture.Value;
        _inputCapture.Value = capture;
        return new CaptureScope(this, previous);
    }

    private sealed class CaptureScope(CodingSession session, SessionInputCapture? previous) : IDisposable
    {
        public void Dispose() => session._inputCapture.Value = previous;
    }

    private List<string> ModeOrder() =>
        [ModeCatalog.Work, ModeCatalog.Plan, .. _modes.Definitions.Select(static mode => mode.Name)];

    private void ApplyMode(string name)
    {
        var custom = _modes.Find(name);
        _planMode = custom is null && name.Equals(ModeCatalog.Plan, StringComparison.OrdinalIgnoreCase);
        _customMode = custom?.Name;
        ReplaceLiveSystem();
        RefreshChrome();
    }

    private void ChangeMode(string argument)
    {
        // Reloading rebuilds the executors, so a running turn keeps the
        // catalog it started with and the choice applies on the next turn.
        var busy = ReloadModesIfIdle();

        var requested = argument.Trim();
        if (requested.Length == 0)
        {
            Note("Mode  " + ModeLabel.For(_planMode, _customMode));
            Note("plan  Built-in reads; no edit, write, or bash");
            Note("work  Built-in edit, write, shell, and background shell tasks");
            foreach (var mode in _modes.Definitions)
            {
                Note($"{mode.Name}  {mode.Description}");
            }

            return;
        }

        SelectMode(requested, announce: !busy);
    }

    private bool ReloadModesIfIdle()
    {
        if (SettingsBusy)
        {
            return true;
        }

        ReloadModes(announce: true);
        return false;
    }

    private void SelectMode(string name, bool announce)
    {
        if (!TrySetMode(name, out var error))
        {
            Error(error);
        }
        else if (announce)
        {
            Note("Mode  " + ModeLabel.For(_planMode, _customMode));
        }
    }

    /// <summary>
    /// Reloads custom modes after a workspace change or <c>/mode</c>. A mode
    /// that is no longer available returns the session to Work.
    /// </summary>
    private void ReloadModes(bool announce)
    {
        _modes = ModeCatalog.Load(_home, _workspace.Root);
        if (announce)
        {
            foreach (var note in _modes.Notes)
            {
                Note(note);
            }
        }

        if (_customMode is not null && _modes.Find(_customMode) is null)
        {
            Note($"Mode '{_customMode}' is not available here; using Work.");
            _customMode = null;
        }

        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshSlashCommands();
        RefreshChrome();
    }

    private void FlushModeNote()
    {
        if (_pendingModeNote is { } note)
        {
            _pendingModeNote = null;
            Note(note);
        }
    }

    /// <summary>
    /// Records a verbose preference chosen from a front-end control and
    /// persists it.
    /// </summary>
    public void SetVerbose(VerboseTarget target, bool enabled)
    {
        SaveSettings(current => target switch
        {
            VerboseTarget.Tools => current.WithVerboseTools(enabled),
            VerboseTarget.Commands => current.WithVerboseCommands(enabled),
            VerboseTarget.Results => current.WithVerboseResults(enabled),
            VerboseTarget.Calls => current.WithVerboseCalls(enabled),
            VerboseTarget.Approvals => current.WithVerboseApprovals(enabled),
            VerboseTarget.Review => current.WithVerboseReview(enabled),
            VerboseTarget.Thinking => current.WithVerboseThinking(enabled),
            _ => current
        });
        PublishPreferences();
    }

    public IReadOnlyList<string> ListStatusLineFields() =>
        [.. StatusLineSettings.AvailableFields, .. _loadedPlugins.StatusFields.Select(field => field.Name)];

    public void SetStatusLine(StatusLineSettings line)
    {
        ArgumentNullException.ThrowIfNull(line);
        // A previously saved plugin field can stay while its plugin is offline.
        var allowed = ListStatusLineFields().Concat(_settings.StatusLine.Fields).ToHashSet(StringComparer.Ordinal);
        if (line.Fields.Any(field => !allowed.Contains(field)))
        {
            throw new ArgumentException("Status line field is no longer available.", nameof(line));
        }

        SaveSettings(settings => settings.WithStatusLine(line));
        PublishPreferences();
    }

    private static void UpdateAgentManifest(string path, Action<JsonObject> update)
    {
        AtomicFile.UpdateText(
            path,
            text =>
            {
                var manifest = text is null ? null : JsonNode.Parse(text) as JsonObject;
                if (manifest is null)
                {
                    throw new InvalidDataException("Agent manifest is invalid.");
                }

                update(manifest);
                return manifest.ToJsonString(HomeJson.Options);
            },
            ownerOnly: false);
    }

    private HarnessSettings UpdatePersistedSettings(Func<HarnessSettings, HarnessSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var persisted = _settingsStore is ISettingsUpdater updater
            ? updater.Update(_persisted, change, _settings.Catalog)
            : change(_persisted);
        if (_settingsStore is not ISettingsUpdater)
        {
            _settingsStore.Save(persisted);
        }

        _persisted = persisted;
        return persisted;
    }

    private void SaveSettings(Func<HarnessSettings, HarnessSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        UpdatePersistedSettings(change);
        _settings = change(_settings);
    }

    /// <summary>
    /// Reports the current unsent draft so attachments the operator deleted
    /// are discarded. Ignored while a turn runs.
    /// </summary>
    public void NotifyDraftChanged(string draft) => NotifyDraftChanged(SessionContent.Legacy(draft));

    /// <summary>Moves available attachments from another draft to the current origin.</summary>
    public bool TryTransferDraftAttachments(SessionContent draft, string? previousOrigin) =>
        _media.TryTransferDraftAttachments(draft, previousOrigin, CurrentOrigin, _queue.Contents());

    /// <summary>Releases owned draft media that the composer no longer references.</summary>
    public void NotifyDraftChanged(SessionContent draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _media.PruneDrafts(draft, CurrentOrigin, _queue.Contents(), _archive, _transcript, _turnActive);
    }

    /// <summary>
    /// Persists a conversation that has content, releases the model clients,
    /// and reports whether it was saved together with the resume copy.
    /// </summary>
    public async Task<SessionClosure> CloseAsync(CancellationToken cancellationToken = default)
    {
        _syntaxService?.Retire();
        _formatter.Retire();
        await _notifier.StopAsync();
        await ClosePluginSessionAsync(cancellationToken);
        await _backgroundTasks.StopAllAsync();
        await _backgroundTasks.FinishReportingAsync();
        await _mcp.DisposeAsync();
        _mcp = McpCatalog.Empty;
        await FlushPromptHistoryAsync();
        return Close();
    }

    public SessionClosure Close()
    {
        ClearFailedRequestRetry();
        _syntaxService?.Retire();
        _formatter.Retire();
        _notifier.Cancel();
        _sideQuestions.Clear(announce: false);
        _topicNaming.Cancel();
        try
        {
            _media.DiscardDrafts(_archive, _transcript);
            if (HasConversation())
            {
                RecordSessionActivity("closed");
                SaveSession();
                return new SessionClosure(_sessionId, true, ResumeHint.ForSaved(_sessionId));
            }

            return new SessionClosure(_sessionId, false, ResumeHint.ForWorkspace());
        }
        finally
        {
            _sessionLock?.Dispose();
            _sessionLock = null;
            _backgroundTasks.Dispose();
            ReleaseChildClients();
            DisposeClient();
        }
    }

    private async Task SavePromptHistoryAsync(string text, CancellationToken cancellationToken)
    {
        if (await _history.SaveAsync(text, cancellationToken) is { } notice)
        {
            Publish(notice);
        }
    }

    private void RememberPrompt(string text)
    {
        var notification = ReportHistoryWriteAsync(_history.Enqueue(text));
        _historyNotifications = _historyNotifications.IsCompletedSuccessfully
            ? notification
            : Task.WhenAll(_historyNotifications, notification);
    }

    private async Task FlushPromptHistoryAsync()
    {
        await _history.FlushAsync();
        await _historyNotifications;
    }

    private async Task ReportHistoryWriteAsync(Task<NoteWritten?> write)
    {
        if (await write is { } notice)
        {
            Publish(notice);
        }
    }

    private ISlashCommand? FindOverridingCommand(string input)
    {
        if (input.Length < 2 || input[0] != '/')
        {
            return null;
        }

        var space = input.IndexOf(' ');
        var verb = space < 0 ? input[1..] : input[1..space];
        return _loadedPlugins.OverridingCommands.FirstOrDefault(command =>
            string.Equals(command.Name, verb, StringComparison.OrdinalIgnoreCase));
    }

    private bool OverriddenByPlugin(string input) => FindOverridingCommand(input) is not null;

    // A plugin command that takes over a built-in verb runs instead of it,
    // including while a turn is active. The plugin owns that choice.
    private bool TryRunOverridingCommand(string input)
    {
        var command = FindOverridingCommand(input.Trim());
        if (command is null)
        {
            return false;
        }

        var trimmed = input.Trim();
        var space = trimmed.IndexOf(' ');
        command.Execute(space < 0 ? string.Empty : trimmed[(space + 1)..].Trim(), new SlashOutput(this));
        return true;
    }

    private async Task<(bool Handled, bool Exit)> TryHandleCommandAsync(
        string input,
        CancellationToken cancellationToken)
    {
        if (TryRunOverridingCommand(input))
        {
            return (true, false);
        }

        if (!SessionCommand.TryParse(input, out var parsed))
        {
            return (false, false);
        }

        if (parsed.Verb == SessionVerb.Compact)
        {
            var scope = CompactionScope.LatestTurn;
            var summarizes = string.IsNullOrWhiteSpace(parsed.Argument);
            if (CompactionFullArguments.IsFullCommand(parsed.Argument))
            {
                if (CompactionFullArguments.TryParse(parsed.Argument!, out var fullError))
                {
                    scope = CompactionScope.Everything;
                    summarizes = true;
                }
                else
                {
                    Error(fullError);
                    return (true, false);
                }
            }

            if (!summarizes)
            {
                _compaction.Handle(parsed.Argument);
                return (true, false);
            }

            try
            {
                await CompactForcedAsync(scope, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Note("Compaction cancelled");
            }

            await ApplyPendingSettingsAsync(cancellationToken);

            if (ConsumeQuit())
            {
                return (true, true);
            }

            return (true, await StartTurnIfQueuedAsync(cancellationToken));
        }

        if (parsed.Verb == SessionVerb.Resume)
        {
            await ResumeSessionAsync(parsed.Argument, cancellationToken);
            return (true, false);
        }

        return await HandleCommandAsync(parsed, cancellationToken);
    }

    private async Task<(bool Handled, bool Exit)> HandleCommandAsync(
        SessionCommand command,
        CancellationToken cancellationToken)
    {
        switch (command.Verb)
        {
            case SessionVerb.Help:
                Publish(new HelpRequested(PluginHelp()));
                return (true, false);
            case SessionVerb.Plan:
                var busy = SettingsBusy;
                TogglePlan();
                if (!busy)
                {
                    Note(ModeLabel.For(_planMode));
                }

                return (true, false);
            case SessionVerb.Mode:
                ChangeMode(command.Argument);
                return (true, false);
            case SessionVerb.Approval:
                ChangeApproval(command.Argument);
                return (true, false);
            case SessionVerb.Context:
                ChangeContext(command.Argument);
                return (true, false);
            case SessionVerb.Tier:
                ChangeCatalogSlot(command.Argument, serviceTier: true);
                return (true, false);
            case SessionVerb.Trim:
                _operator.ChangeResourceTrim(command.Argument);
                return (true, false);
            case SessionVerb.NativeTools:
                ChangeNativeTools(command.Argument);
                return (true, false);
            case SessionVerb.Speed:
                ChangeCatalogSlot(command.Argument, serviceTier: false);
                return (true, false);
            case SessionVerb.Thinking:
                ChangeThinking(command.Argument);
                return (true, false);
            case SessionVerb.Estimator:
                ChangeEstimator(command.Argument);
                return (true, false);
            case SessionVerb.Tokens:
                _preferences.ChangeEstimatedTokens(command.Argument);
                return (true, false);
            case SessionVerb.Verbose:
                _preferences.ChangeVerbose(command.Argument);
                return (true, false);
            case SessionVerb.Model:
                await ChangeModelAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.PromptSet:
                ChangePromptSet(command.Argument);
                return (true, false);
            case SessionVerb.PromptAttachment:
                ChangePromptAttachments(command.Argument);
                return (true, false);
            case SessionVerb.Status:
                ShowStatus(command.Argument);
                return (true, false);
            case SessionVerb.Stats:
                ShowStats(command.Argument);
                return (true, false);
            case SessionVerb.Btw:
                if (string.IsNullOrWhiteSpace(command.Argument))
                {
                    ShowSideQuestion();
                }
                else
                {
                    AskSide(command.Argument.Trim());
                }

                return (true, false);
            case SessionVerb.StatusLine:
                _preferences.ChangeStatusLine(command.Argument);
                return (true, false);
            case SessionVerb.Clear:
                await RebindPluginSessionAsync(BeginNewSession, cancellationToken);
                // Snapshot chrome, including the new session id and topic, updates
                // only from ChromeChanged. Resume and fork refresh before their redraw.
                RefreshChrome();
                Publish(new ConversationCleared());
                PublishCacheUsage();
                ShowUsage(null, null);
                Note("New conversation");
                return (true, false);
            case SessionVerb.Access:
                _access.Change(command.Argument);
                return (true, false);
            case SessionVerb.Cd:
                await ChangeDirectoryAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Space:
                await ChangeSpaceAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Trust:
                return (true, await ChangeTrustAsync(command.Argument, cancellationToken));
            case SessionVerb.Rules:
                _operator.ChangeRules(command.Argument);
                return (true, false);
            case SessionVerb.Theme:
                await ChangeThemeAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Retry:
                await RetryFailedRequestAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Notify:
                await _operator.ChangeNotifyAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Formatters:
                _operator.ChangeFormatters(command.Argument);
                return (true, false);
            case SessionVerb.Login:
                await SignInAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Logout:
                await SignOutAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Fork:
                await ForkSessionAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Agents:
                ChangeAgents(command.Argument);
                return (true, false);
            case SessionVerb.Child:
                await ShowChildAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Quick:
                await HandleQuickAsync(command.Argument, queueOnly: _turnActive || _compacting, cancellationToken);
                return (true, false);
            case SessionVerb.Edit:
                Note("The full-screen editor opens from the terminal with /edit or F8.");
                return (true, false);
            case SessionVerb.Sessions:
                ShowSessions(command.Argument);
                return (true, false);
            case SessionVerb.Compact:
                return (true, false);
            case SessionVerb.Describe:
                _resourceModels.Handle(command.Argument);
                return (true, false);
            case SessionVerb.Topic:
                _topic.Handle(command.Argument);
                return (true, false);
            case SessionVerb.Title:
                _topic.ChangeTitle(command.Argument);
                return (true, false);
            case SessionVerb.Pursue:
                await ChangePursueAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Todos:
                _preferences.ChangeTodos(command.Argument);
                return (true, false);
            case SessionVerb.Tools:
                await ChangeToolsAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Plugins:
                await ChangePluginsAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Skills:
                ChangeSkills(command.Argument);
                return (true, false);
            case SessionVerb.Web:
                ChangeWeb(command.Argument);
                return (true, false);
            case SessionVerb.Mcp:
                await ChangeMcpAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Attach:
                AttachImage(command.Argument);
                return (true, false);
            case SessionVerb.Export:
                ExportSession(command.Argument);
                return (true, false);
            case SessionVerb.Quit:
                return (true, true);
            case SessionVerb.Unknown:
                if (_plugins.TryExecute(command.Argument, new SlashOutput(this))
                    || _loadedPlugins.TryExecute(command.Argument, new SlashOutput(this)))
                {
                    return (true, false);
                }

                if (await TryRunMcpPromptAsync(command.Argument, cancellationToken))
                {
                    return (true, false);
                }

                Error("Unknown command  " + command.Argument);
                return (true, false);
            default:
                return (false, false);
        }
    }

    /// <summary>
    /// Adds or replaces a session directory rule. This does not bypass action approval
    /// and does not sandbox shell processes or extensions.
    /// </summary>
    public bool TrySetDirectoryAccess(string path, string mode, out string error)
    {
        error = string.Empty;
        if (_turnActive || _compactSource is not null)
        {
            error = "Finish the current turn before changing directory access.";
            return false;
        }

        if (!TryResolveDirectoryAccess(path, mode, out var rule, out error))
        {
            return false;
        }

        _workspace.Access.Set(rule.Path, rule.Mode, rule.SourcePath);
        ReplaceLiveSystem();
        SaveSession();
        return true;
    }

    private bool TryResolveDirectoryAccess(string path, string mode, out DirectoryAccess rule, out string error)
    {
        rule = null!;
        error = string.Empty;
        if (mode is not ("read" or "write"))
        {
            error = "Access mode must be read or write.";
            return false;
        }

        if (!_workspace.TryResolve(path, out var fullPath, out error)
            || !_workspace.TryGetEntryPath(path, out var sourcePath, out error))
        {
            return false;
        }

        if (Workspace.IsCredentialPath(path) || Workspace.IsCredentialPath(fullPath))
        {
            error = "Credential directories cannot be granted access.";
            return false;
        }

        rule = new DirectoryAccess(Path.TrimEndingDirectorySeparator(fullPath), mode,
            Path.TrimEndingDirectorySeparator(sourcePath));
        return true;
    }

    private void ApplyLaunchAccess(IReadOnlyList<DirectoryAccess> launchAccess)
    {
        var initialAccess = new List<DirectoryAccess>();
        foreach (var rule in launchAccess)
        {
            if (rule is null || !TryResolveDirectoryAccess(rule.Path, rule.Mode, out var resolved, out _))
            {
                throw new ArgumentException("Launch directory access is invalid.", nameof(launchAccess));
            }

            resolved = resolved with { SourcePath = rule.SourcePath ?? resolved.SourcePath };
            if (!DirectoryAccessPolicy.TryValidateSaved([resolved], out _))
            {
                throw new ArgumentException("Launch directory access is invalid.", nameof(launchAccess));
            }

            initialAccess.Add(resolved);
        }

        foreach (var rule in initialAccess)
        {
            _workspace.Access.Set(rule.Path, rule.Mode, rule.SourcePath);
        }

        if (initialAccess.Count > 0)
        {
            ReplaceLiveSystem();
            SaveSession();
        }
    }

    /// <summary>
    /// Copies this workspace's Home defaults into the session. Flags and
    /// resume do not call this. Skipped entries stay in the file.
    /// </summary>
    private void SeedWorkspaceDefaults()
    {
        var store = new WorkspaceAccessStore(_home);
        if (!store.TrySeed(_workspace.Root, out var rules, out var error, out var skipped))
        {
            Error(error);
            return;
        }

        foreach (var skippedError in skipped)
        {
            Error(skippedError);
        }

        if (rules.Count == 0)
        {
            return;
        }

        foreach (var rule in rules)
        {
            _workspace.Access.Set(rule.Path, rule.Mode, rule.SourcePath);
        }

        ReplaceLiveSystem();
        SaveSession();
    }

    /// <summary>
    /// Makes <paramref name="roots"/> the only rules outside the workspace,
    /// as an ACP client's additional roots require. Rules on or inside the
    /// workspace stay: they only narrow access. A new session seeds them from
    /// the Home defaults for this workspace; a resumed one keeps its own.
    /// </summary>
    private void ReplaceOutsideRoots(IReadOnlyList<DirectoryAccess> roots, bool seedDefaults)
    {
        var narrowing = _workspace.Access.Snapshot().Where(rule => InsideWorkspace(rule.Path)).ToList();
        if (seedDefaults)
        {
            var store = new WorkspaceAccessStore(_home);
            if (store.TrySeed(_workspace.Root, out var defaults, out var error, out var skipped))
            {
                foreach (var skippedError in skipped)
                {
                    Error(skippedError);
                }

                narrowing.AddRange(defaults.Where(rule => InsideWorkspace(rule.Path)));
            }
            else
            {
                Error(error);
            }
        }

        _workspace.Access.Clear();
        foreach (var rule in narrowing.Concat(roots))
        {
            _workspace.Access.Set(rule.Path, rule.Mode, rule.SourcePath);
        }

        ReplaceLiveSystem();
        SaveSession();
    }

    private bool InsideWorkspace(string fullPath) =>
        _workspace.Contains(Path.TrimEndingDirectorySeparator(fullPath))
        || string.Equals(
            Path.TrimEndingDirectorySeparator(fullPath),
            Path.TrimEndingDirectorySeparator(_workspace.Root),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private void ChangeApproval(string argument)
    {
        if (_reviewers.TryHandle(argument))
        {
            return;
        }

        ApprovalMode selected;
        if (string.IsNullOrWhiteSpace(argument))
        {
            selected = ApprovalMode.Next(_pendingApproval ?? _approval);
        }
        else
        {
            try
            {
                selected = ApprovalMode.Parse(argument);
            }
            catch (ArgumentException exception)
            {
                Error(exception.Message);
                return;
            }
        }

        SelectApproval(selected);
    }

    private void SelectApproval(ApprovalMode selected)
    {
        if (SettingsBusy)
        {
            if (selected == _approval)
            {
                _pendingApproval = null;
                KeepActive("Approval  " + ApprovalLabel.For(selected));
                return;
            }

            _pendingApproval = selected;
            Deferred("Approval  " + ApprovalLabel.For(selected));
            return;
        }

        _approval = selected;
        SaveSettings(current => current.WithApproval(_approval));
        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshChrome();
        Note("Approval  " + ApprovalLabel.For(_approval));
    }

    private bool TryPrepareReviewerClient(
        ApprovalModelSettings settings,
        bool extended,
        out IStreamingChatClient? client,
        out string error)
    {
        client = null;
        error = string.Empty;
        if (!settings.Enabled)
        {
            return true;
        }

        HarnessSettings approvalSettings;
        try
        {
            approvalSettings = _settings.ForReviewer(settings);
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or KeyNotFoundException)
        {
            error = exception.Message;
            return false;
        }

        if (!_credentials.TryResolve(approvalSettings.ActiveProvider, out var apiKey, out error))
        {
            return false;
        }

        try
        {
            client = CreateClient(approvalSettings, extended ? PluginHttpPurpose.ExtendedReview : PluginHttpPurpose.Review);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
    }

    private void ReplaceReviewerClient(bool extended, ApprovalModelSettings settings, IStreamingChatClient? client)
    {
        if (extended)
        {
            _models.SetExtended(client, client is null ? null : ApprovalClientKey(settings));
            return;
        }

        _models.SetApproval(client, client is null ? null : ApprovalClientKey(settings));
        _clientView.ReleaseReview();
    }

    private void ChangeContext(string argument)
    {
        var busy = SettingsBusy || _compactSource is not null;
        var prospective = busy ? ProspectiveSettings() : _settings;
        var windows = prospective.ActiveModel.ContextWindows;
        int selected;
        if (string.IsNullOrWhiteSpace(argument))
        {
            var index = Array.IndexOf(windows.ToArray(), prospective.ContextWindow);
            selected = windows[(index + 1) % windows.Count];
        }
        else if (!ContextWindowSelection.TryParse(argument, out selected))
        {
            ContextUnavailable(windows);
            return;
        }

        SelectContext(selected);
    }

    private void ContextUnavailable(IReadOnlyList<int> windows) =>
        Error("Context window is not available for this model. Available: "
            + string.Join(", ", windows.Select(ContextWindowSelection.Format)));

    private void SelectContext(int selected)
    {
        var busy = SettingsBusy || _compactSource is not null;
        var windows = (busy ? ProspectiveSettings() : _settings).ActiveModel.ContextWindows;
        if (!windows.Contains(selected))
        {
            ContextUnavailable(windows);
            return;
        }

        if (busy)
        {
            var label = "Context  " + ContextWindowSelection.Format(selected);
            if (_pendingModel is null && selected == _settings.ContextWindow)
            {
                _pendingContext = null;
                KeepActive(label);
                return;
            }

            _pendingContext = selected;
            Deferred(label);
            return;
        }

        var provider = _settings.Provider;
        var model = _settings.Model;
        var next = _settings.WithContextWindow(provider, model, selected);
        if (!TryReplaceWorkClient(next, out var error))
        {
            Error(error);
            return;
        }

        SaveSettings(current => current.WithContextWindow(provider, model, selected));
        _clientView.ReleaseSession(_models.Work, _models.Multimodal);
        _models.ReleaseDescriptions();
        ReleaseFittedApprovalClient();
        if (!RefreshSummaryClient(out var summaryError))
        {
            Error(summaryError);
        }

        // Review captured the previous client. Rebind it after the cap changes.
        RebuildExecutors();

        RefreshChrome();
        ShowUsage(_usage.ShownUsage(), _usage.ShownCumulative());
        Note("Context  " + ContextWindowSelection.Format(selected));
    }

    private void ChangeCatalogSlot(string argument, bool serviceTier)
    {
        var busy = SettingsBusy || _compactSource is not null;
        var prospective = busy ? ProspectiveSettings() : _settings;
        var model = prospective.ActiveModel;
        var tokens = serviceTier ? model.ServiceTiers : model.Speeds;
        var label = serviceTier ? "Service tier" : "Speed";
        if (tokens.Count == 0)
        {
            Error(label + " is not available for this model.");
            return;
        }

        string? selected;
        if (string.IsNullOrWhiteSpace(argument))
        {
            var current = serviceTier ? prospective.ServiceTier : prospective.Speed;
            selected = CatalogSlots.Next(current, tokens);
        }
        else if (CatalogToken.IsUnset(argument))
        {
            selected = null;
        }
        else if (!CatalogToken.TryNormalize(argument, out selected))
        {
            Error(
                label + " is not available for this model. Available: unset, " + string.Join(", ", tokens));
            return;
        }

        SelectCatalogSlot(serviceTier, selected);
    }

    private void SelectCatalogSlot(bool serviceTier, string? selected)
    {
        var busy = SettingsBusy || _compactSource is not null;
        var model = (busy ? ProspectiveSettings() : _settings).ActiveModel;
        var tokens = serviceTier ? model.ServiceTiers : model.Speeds;
        var label = serviceTier ? "Service tier" : "Speed";
        if (tokens.Count == 0)
        {
            Error(label + " is not available for this model.");
            return;
        }

        if (selected is not null && !CatalogSlots.Contains(tokens, selected))
        {
            Error(label + " is not available for this model. Available: unset, " + string.Join(", ", tokens));
            return;
        }

        if (busy)
        {
            DeferCatalogSlot(serviceTier, selected);
            return;
        }

        ApplyCatalogSlot(serviceTier, selected);
    }

    /// <summary>
    /// Records a model for the next turn. The credential and the image check
    /// run now, so a refusal reaches the operator when the command is typed.
    /// The pending context, tier, and speed belonged to the previous choice
    /// and are dropped.
    /// </summary>
    private void DeferModel(ModelSelection selection)
    {
        var active = selection.Provider == _settings.Provider
            && string.Equals(selection.Model, _settings.Model, StringComparison.Ordinal);
        if (active && !_applyingPendingModel)
        {
            _pendingModel = null;
            ClearPendingModelSlots();
            KeepActive("Model  " + selection);
            return;
        }

        var next = _settings.WithSelection(selection.Provider, selection.Model);
        if (!_credentials.TryResolve(next.ActiveProvider, out _, out var credentialError))
        {
            Error(credentialError);
            return;
        }

        if ((_media.HasPendingImages || HasReferencedImages()) && !next.ActiveModel.ImageInput)
        {
            Error("The selected model cannot continue a session containing images.");
            return;
        }

        _pendingModel = selection;
        ClearPendingModelSlots();
        if (_pendingThinking is { } thinking && !ThinkingFits(next.ActiveModel, thinking))
        {
            _pendingThinking = null;
        }

        Deferred("Model  " + selection);
    }

    private static bool ThinkingFits(ModelSettings model, ThinkingSelection selection) =>
        model.Thinking
        && (selection == ThinkingSelection.Default
            || (selection == ThinkingSelection.Off ? model.ThinkingCanDisable : model.AllowsEffort(selection.Value)));

    private static string SlotNote(bool serviceTier, string? selected) =>
        (serviceTier ? "Tier  " : "Speed  ")
        + (selected is null ? "not set" : DisplayCase.Token(selected));

    private void DeferCatalogSlot(bool serviceTier, string? selected)
    {
        var active = serviceTier ? _settings.ServiceTier : _settings.Speed;
        var keep = _pendingModel is null && string.Equals(selected, active, StringComparison.Ordinal);
        if (serviceTier)
        {
            _pendingTierSet = !keep;
            _pendingTier = keep ? null : selected;
        }
        else
        {
            _pendingSpeedSet = !keep;
            _pendingSpeed = keep ? null : selected;
        }

        if (keep)
        {
            KeepActive(SlotNote(serviceTier, selected));
            return;
        }

        Deferred(SlotNote(serviceTier, selected));
    }

    /// <summary>
    /// Selects a token the active model lists, or unsets the slot, rebuilds
    /// the clients, and saves the choice. A token the model no longer lists
    /// writes an error.
    /// </summary>
    private void ApplyCatalogSlot(bool serviceTier, string? selected)
    {
        var model = _settings.ActiveModel;
        var tokens = serviceTier ? model.ServiceTiers : model.Speeds;
        var label = serviceTier ? "Service tier" : "Speed";
        if (selected is not null && !CatalogSlots.Contains(tokens, selected))
        {
            Error(label + " is not available for this model. Available: " + string.Join(", ", tokens));
            return;
        }

        var provider = _settings.Provider;
        var modelName = _settings.Model;
        var next = serviceTier
            ? _settings.WithTier(provider, modelName, selected)
            : _settings.WithSpeed(provider, modelName, selected);
        if (!TryReplaceWorkClient(next, out var error))
        {
            Error(error);
            return;
        }

        SaveSettings(current => serviceTier
            ? current.WithTier(provider, modelName, selected)
            : current.WithSpeed(provider, modelName, selected));
        // Side models set their own slots, so only the session client changes.
        _clientView.ReleaseSession(_models.Work, _models.Multimodal);
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        Note(SlotNote(serviceTier, selected));
    }

    private bool TryReplaceWorkClient(HarnessSettings next, out string error)
    {
        IStreamingChatClient? nextClient = null;
        IStreamingMultimodalChatClient? nextMultimodal;
        try
        {
            nextClient = CreateClient(next);
            nextMultimodal = CreateMultimodalClient(next);
            if ((_media.HasPendingImages || HasReferencedImages()) && !SupportsImageInput(next, nextMultimodal))
            {
                _models.ReleaseUnused(nextClient);
                _models.ReleaseUnused(nextMultimodal);
                error = "The selected model cannot continue a session containing images.";
                return false;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _models.ReleaseUnused(nextClient);
            error = exception.Message;
            return false;
        }

        _models.ReplaceWork(nextClient, nextMultimodal);
        if (!next.CompactionModel.Enabled)
        {
            _models.SetCompaction(null, null);
            _compactor = CreateCompactor();
        }

        error = string.Empty;
        return true;
    }

    private bool RefreshSummaryClient(out string error)
    {
        error = string.Empty;
        if (!_settings.CompactionModel.Enabled)
        {
            _models.SetCompaction(null, null);
            _compactor = CreateCompactor();
            return true;
        }

        if (!TryPrepareCompactionClient(_settings.CompactionModel, out var client, out var prepareError)
            || client is null)
        {
            error = string.IsNullOrWhiteSpace(prepareError)
                ? "The compaction model could not be refreshed."
                : "The compaction model could not be refreshed: " + prepareError;
            return false;
        }

        ReplaceCompactionClient(_settings.CompactionModel, client);
        return true;
    }

    private void ChangeThinking(string argument)
    {
        var busy = SettingsBusy;
        var model = busy ? ProspectiveSettings().ActiveModel : _settings.ActiveModel;
        if (!model.Thinking)
        {
            Error("The selected model does not support thinking.");
            return;
        }

        ThinkingSelection selected;
        if (string.IsNullOrWhiteSpace(argument))
        {
            selected = ThinkingSelection.Next(
                _pendingThinking ?? ProspectiveSettings().ThinkingEffort,
                model);
        }
        else
        {
            ThinkingSelection selection;
            try
            {
                selection = ThinkingSelection.Parse(argument);
            }
            catch (ArgumentException exception)
            {
                Error(exception.Message);
                return;
            }

            if (selection == ThinkingSelection.Off && !model.ThinkingCanDisable)
            {
                Error("The selected model cannot disable thinking.");
                return;
            }

            if (selection != ThinkingSelection.Default
                && selection != ThinkingSelection.Off
                && !model.AllowsEffort(selection.Value))
            {
                Error(
                    $"Thinking effort '{selection.Value}' is not available for this model.");
                return;
            }

            selected = selection;
        }

        if (busy)
        {
            var current = _pendingThinking ?? ProspectiveSettings().ThinkingEffort;
            if (selected == current)
            {
                _pendingThinking = null;
                KeepActive("Thinking  " + ThinkingLabel.For(selected));
                return;
            }

            _pendingThinking = selected;
            Deferred("Thinking  " + ThinkingLabel.For(selected));
            return;
        }

        _thinkingEffort = selected;
        SaveSettings(current => current.WithThinkingEffort(_thinkingEffort));
        RebuildExecutors();
        RefreshChrome();
        Note("Thinking  " + ThinkingLabel.For(_thinkingEffort));
    }

    private void QueueModelChange(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            var catalog = _settings.Catalog;
            var current = new ModelSelection(_settings.Provider, _settings.Model);
            var models = catalog.Providers.Keys
                .Select(name => new ProviderName(name))
                .SelectMany(provider => catalog.GetModelNames(provider)
                    .Select(model => new ModelSelection(provider, model)));
            Publish(new ModelsReported(
                [.. models],
                current,
                ModelSelection.FormatCatalog(catalog, current.Provider, current.Model)));
            return;
        }

        if (!ModelSelection.TryResolve(
                _settings.Catalog,
                _settings.Provider,
                argument,
                out var selection,
                out var resolveError)
            || selection is null)
        {
            Error(resolveError);
            return;
        }

        DeferModel(selection);
    }

    private async Task ChangeModelAsync(string argument, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            var catalog = _settings.Catalog;
            var current = new ModelSelection(_settings.Provider, _settings.Model);
            var models = catalog.Providers.Keys
                .Select(name => new ProviderName(name))
                .SelectMany(provider => catalog.GetModelNames(provider)
                    .Select(model => new ModelSelection(provider, model)));
            Publish(new ModelsReported(
                [.. models],
                current,
                ModelSelection.FormatCatalog(catalog, current.Provider, current.Model)));
            return;
        }

        if (!ModelSelection.TryResolve(
                _settings.Catalog,
                _settings.Provider,
                argument,
                out var selection,
                out var resolveError)
            || selection is null)
        {
            Error(resolveError);
            return;
        }

        await SelectModelAsync(selection, SettingsBusy, cancellationToken);
    }

    private async Task SelectModelAsync(ModelSelection selection, bool defer, CancellationToken cancellationToken)
    {
        if (defer)
        {
            DeferModel(selection);
            return;
        }

        await ApplyModelAsync(selection, cancellationToken);
    }

    private async Task ApplyModelAsync(ModelSelection selection, CancellationToken cancellationToken)
    {
        if (selection.Provider == _settings.Provider
            && string.Equals(selection.Model, _settings.Model, StringComparison.Ordinal))
        {
            Note("Model  " + selection);
            return;
        }

        var nextSettings = _settings.WithSelection(selection.Provider, selection.Model);
        if (!_credentials.TryResolve(
                nextSettings.ActiveProvider,
                out _,
                out var credentialError))
        {
            Error(credentialError);
            return;
        }

        IStreamingChatClient? nextClient = null;
        IStreamingMultimodalChatClient? nextMultimodalClient;
        try
        {
            nextClient = CreateClient(nextSettings);
            nextMultimodalClient = CreateMultimodalClient(nextSettings);
            if ((_media.HasPendingImages || HasReferencedImages())
                && !SupportsImageInput(nextSettings, nextMultimodalClient))
            {
                _models.ReleaseUnused(nextClient);
                _models.ReleaseUnused(nextMultimodalClient);
                Error(
                    "The selected model cannot continue a session containing images.");
                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _models.ReleaseUnused(nextClient);
            Error(exception.Message);
            return;
        }

        HarnessSettings persisted;
        try
        {
            if (_settingsStore is ISettingsUpdater updater
                && _persisted.Catalog.Providers.ContainsKey(selection.Provider.Value)
                && _persisted.Catalog.GetModelNames(selection.Provider).Contains(selection.Model, StringComparer.Ordinal))
            {
                persisted = await updater.UpdateAsync(
                    _persisted,
                    current => current.WithSelection(nextSettings.Provider, nextSettings.Model),
                    cancellationToken,
                    _settings.Catalog);
            }
            else
            {
                persisted = _persisted;
            }
        }
        catch (KeyNotFoundException)
        {
            persisted = _persisted;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _models.ReleaseUnused(nextClient);
            _models.ReleaseUnused(nextMultimodalClient);
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or System.Text.Json.JsonException)
        {
            _models.ReleaseUnused(nextClient);
            _models.ReleaseUnused(nextMultimodalClient);
            Error("Could not save config.json. " + exception.Message);
            return;
        }

        _models.ReplaceWork(nextClient, nextMultimodalClient);
        if (!_settings.CompactionModel.Enabled)
        {
            _models.SetCompaction(null, null);
            _compactor = CreateCompactor();
        }
        _settings = nextSettings;
        _persisted = persisted;
        _thinkingEffort = nextSettings.ThinkingEffort;
        _clientView.ReleaseSession(_models.Work, _models.Multimodal);
        ReplaceLiveSystem();
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        ShowUsage(_usage.ShownUsage(), _usage.ShownCumulative());
        Note("Model  " + selection);
    }

    private void ExportSession(string argument)
    {
        if (_turnActive)
        {
            Error("Finish the current turn before exporting.");
            return;
        }

        if (!_exporter.TryPrepareCommand(
                argument, _sessionId, _workspace.Root, _settings.ExportDirectory, out var target, out var message))
        {
            Error(message);
            return;
        }

        if (target is null || _exporter.TryWrite(target, CreateExportData(target), out message))
        {
            Note(message);
            return;
        }

        Error(message);
    }

    /// <summary>
    /// Renders the conversation as <c>/export</c> would, without writing a
    /// file, so a remote front end can deliver it. <paramref name="format"/>
    /// is <c>markdown</c> or <c>json</c>. Refused while a turn runs.
    /// </summary>
    public bool TryExport(
        string format,
        bool includeSystem,
        out SessionExportContent? content,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (_turnActive)
        {
            content = null;
            error = "Finish the current turn before exporting.";
            return false;
        }

        content = null;
        if (!SessionExporter.TryPrepare(_sessionId, format, includeSystem, out var target, out error))
        {
            return false;
        }

        content = _exporter.Render(target, CreateExportData(target));
        return true;
    }

    private SessionExportData CreateExportData(SessionExportTarget target) =>
        new(
            CreateExportMetadata(),
            _archive.Snapshot(),
            _todos.Snapshot(),
            target.IncludeSystem ? CurrentSystemText() : null,
            CreateDocument);

    private SessionExportMetadata CreateExportMetadata() =>
        new(
            _sessionId,
            _workspace.Root,
            _settings.Provider.Value,
            _settings.Model,
            _promptResolution.PromptSet,
            _planMode,
            DateTimeOffset.UtcNow,
            _customMode);

    private void ExportPromptTemplates(string? explicitDirectory)
    {
        if (_turnActive)
        {
            Error("Finish the current turn before exporting prompts.");
            return;
        }

        string directory;
        if (string.IsNullOrWhiteSpace(explicitDirectory))
        {
            if (!ExportDirectory.TryResolve(_settings.ExportDirectory, _home, _workspace.Root,
                    out var exportRoot, out var resolveError))
            {
                Error(resolveError);
                return;
            }

            directory = Path.Combine(exportRoot, "prompts");
        }
        else if (!ExportPath.TryResolveOutputPath(
                     explicitDirectory,
                     _workspace.Root,
                     _home,
                     out directory,
                     out var error))
        {
            Error(error);
            return;
        }

        if (!ExportFilesystem.TryEnsureDirectory(directory, out var ensureError))
        {
            Error(ensureError);
            return;
        }

        try
        {
            PromptTemplateExport.Write(directory);
            Note("Exported prompts  " + directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error("Export failed  " + exception.Message);
        }
    }

    private void ChangePromptSet(string argument)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = string.IsNullOrWhiteSpace(argument)
                ? []
                : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        if (tokens.Count > 0
            && string.Equals(tokens[0], "export", StringComparison.OrdinalIgnoreCase))
        {
            if (tokens.Count > 2)
            {
                Error("Prompt export accepts at most one directory.");
                return;
            }

            ExportPromptTemplates(tokens.Count > 1 ? tokens[1] : null);
            return;
        }

        if (tokens.Count == 0)
        {
            Note(PromptSelectionText.Format(_promptResolution));
            return;
        }

        if (string.Equals(tokens[0], "--reload", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReloadPromptFiles(tokens, "/promptset --reload"))
            {
                Note("Prompts reloaded.");
                Note(PromptSelectionText.Format(_promptResolution));
            }

            return;
        }

        if (!PromptSetChangeArguments.TryParseName(tokens, out var requested, out var parseError))
        {
            Error(parseError);
            return;
        }

        SelectPromptSet(requested);
    }

    private void SelectPromptSet(string requested)
    {
        if (_turnActive)
        {
            Error("Finish the current turn before switching prompt sets.");
            return;
        }

        if (_settings.PromptSetOverride is not null)
        {
            Error(
                "Prompt set "
                + _settings.PromptSetOverride
                + " is forced for this process.");
            return;
        }

        if (string.Equals(requested, PromptSetNames.Default, StringComparison.Ordinal))
        {
            if (!PromptSetInventory.TryDisableAll(_home, out var disableError))
            {
                Error(disableError);
                return;
            }
        }
        else if (!_promptStore.ContainsSet(requested))
        {
            Error("Prompt set not found  " + requested);
            return;
        }
        else if (!PromptSetInventory.TryEnable(_home, requested, out var enableError))
        {
            Error(enableError);
            return;
        }

        ReloadPrompts(refreshDependents: true);
        Note("Prompt set  " + _promptResolution.PromptSet);
    }

    private void ChangePromptAttachments(string argument)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = string.IsNullOrWhiteSpace(argument)
                ? []
                : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        if (tokens.Count == 0)
        {
            ShowPromptAttachments();
            return;
        }

        if (string.Equals(tokens[0], "reload", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReloadPromptFiles(tokens, "/promptattach reload"))
            {
                ShowPromptAttachments("Prompts reloaded.");
            }

            return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before changing prompt attachments.");
            return;
        }

        if (!_settings.UsePromptAttachments)
        {
            Error("Prompt attachments are off for this process.");
            return;
        }

        if (!PromptAttachmentChangeArguments.TryParse(tokens, out var action, out var name, out var parseError))
        {
            Error(parseError);
            return;
        }

        if (IsForcedAttachment(name))
        {
            Error($"Prompt attachment '{name}' is forced for this process.");
            return;
        }

        var changed = false;
        if (action == "enable")
        {
            if (!AttachmentAvailable(name))
            {
                parseError = "Prompt attachment not found  " + name;
            }
            else if (AttachmentEnabled(name))
            {
                parseError = $"Prompt attachment '{name}' is already enabled.";
            }
            else
            {
                changed = PromptAttachmentInventory.TrySetEnabled(
                    _home,
                    _workspace.Root,
                    name,
                    source: null,
                    enabled: true,
                    out parseError);
            }
        }
        else if (action == "disable")
        {
            if (!AttachmentEnabled(name))
            {
                parseError = $"Prompt attachment '{name}' is not enabled.";
            }
            else
            {
                changed = PromptAttachmentInventory.TrySetEnabled(
                    _home,
                    _workspace.Root,
                    name,
                    source: null,
                    enabled: false,
                    out parseError);
            }
        }
        else if (action == "up")
        {
            changed = PromptAttachmentInventory.TryMove(
                _home,
                _workspace.Root,
                name,
                earlier: true,
                out parseError);
        }
        else if (action == "down")
        {
            changed = PromptAttachmentInventory.TryMove(
                _home,
                _workspace.Root,
                name,
                earlier: false,
                out parseError);
        }
        else
        {
            parseError = "Prompt attachments accept enable, disable, up, or down, and one name.";
        }

        if (!changed)
        {
            Error(parseError);
            return;
        }

        ReloadPrompts(refreshDependents: true);
        ShowPromptAttachments(action switch
        {
            "enable" => $"Enabled '{name}'.",
            "disable" => $"Disabled '{name}'.",
            "up" => $"Moved '{name}' earlier.",
            "down" => $"Moved '{name}' later.",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        });
    }

    private void ShowPromptAttachments(string? change = null) =>
        Publish(new DocumentWritten(PromptAttachmentReport.Create(
            _promptResolution, _settings.UsePromptAttachments, _settings.PromptAttachments, change)));

    private bool AttachmentAvailable(string name)
    {
        foreach (var entry in _promptResolution.Attachments)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private bool AttachmentEnabled(string name)
    {
        foreach (var entry in _promptResolution.Attachments)
        {
            if (entry.Enabled && string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private async Task ChangeToolsAsync(string argument, CancellationToken cancellationToken)
    {
        var parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            ShowTools();
            return;
        }

        var command = parts[0].ToLowerInvariant();
        if (command == "builtin")
        {
            ChangeBuiltInTools(parts);
            return;
        }

        if (command == "approval" && parts.Length == 1)
        {
            Note(ToolListText.FormatApproval(_settings.ExternalToolApproval));
            return;
        }

        if (command is "home" or "project")
        {
            if (CatalogCommand.LooksLike(parts))
            {
                await ChangeToolSetAsync(parts, cancellationToken);
                return;
            }

            await ChangeToolApprovalAsync(command, parts, cancellationToken);
            return;
        }

        if (CatalogCommand.LooksLike(parts))
        {
            await ChangeToolSetAsync(parts, cancellationToken);
            return;
        }

        if (command is "on" or "off" or "reload")
        {
            if (parts.Length != 1)
            {
                WriteToolsUsage();
                return;
            }

            await ChangeToolLoadingAsync(command, cancellationToken);
            return;
        }

        WriteToolsUsage();
    }

    /// <summary>
    /// Runs <c>/mcp__server__prompt name=value</c>: asks the server for the
    /// prompt, then submits its text as an ordinary user message.
    /// </summary>
    private async Task<bool> TryRunMcpPromptAsync(string raw, CancellationToken cancellationToken)
    {
        var text = raw.Trim().TrimStart('/');
        var space = text.IndexOf(' ');
        var name = space < 0 ? text : text[..space];
        var entry = _mcp.Prompts.FirstOrDefault(item => item.Command == name);
        if (entry is null)
        {
            return false;
        }

        // Starting a turn while one runs would interleave two turns on one transcript.
        if (_turnActive || _compacting)
        {
            RefuseCommand(raw);
            return true;
        }

        if (!McpPromptText.TryParseArguments(
                entry,
                space < 0 ? string.Empty : text[(space + 1)..],
                out var values,
                out var error))
        {
            Error(error);
            return true;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (entry.TimeoutSeconds is { } seconds)
        {
            limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        }

        string message;
        try
        {
            var result = await entry.Client.GetPromptAsync(
                entry.RemoteName,
                values.ToDictionary(pair => pair.Key, pair => (object?)pair.Value),
                cancellationToken: limit.Token);
            message = McpPromptText.ToUserMessage(result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Error($"MCP server '{entry.ServerName}' did not return the prompt in time.");
            return true;
        }
        catch (Exception exception) when (exception is ModelContextProtocol.McpException or IOException)
        {
            Error($"MCP server '{entry.ServerName}' could not return the prompt. {exception.Message}");
            return true;
        }

        if (message.Length == 0)
        {
            Error($"MCP prompt '{entry.RemoteName}' from '{entry.ServerName}' is empty.");
            return true;
        }

        await StartTurnAsync(message, cancellationToken, attachPendingImages: false);
        return true;
    }

    /// <summary>
    /// A server reported a different tool list. The session reloads between
    /// turns, so this only records that it must; it never changes tools mid-turn.
    /// </summary>
    private void NoteMcpToolsChanged(string serverName)
    {
        lock (_mcpGate)
        {
            _mcpChanged.Add(serverName);
        }
    }

    private async Task ApplyMcpToolChangesAsync(CancellationToken cancellationToken)
    {
        string[] changed;
        lock (_mcpGate)
        {
            changed = [.. _mcpChanged.Order(StringComparer.Ordinal)];
            _mcpChanged.Clear();
        }

        if (changed.Length == 0 || !_settings.Mcp)
        {
            return;
        }

        await ReloadMcpAsync(cancellationToken);
        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshSlashCommands();
        Note("MCP tools changed  " + string.Join(", ", changed));
    }

    private async Task ChangeMcpAsync(string argument, CancellationToken cancellationToken)
    {
        if (!McpCommand.TryParse(argument, out var command))
        {
            Error(McpCommand.UsageText);
            return;
        }

        switch (command.Verb)
        {
            case "status":
                Note(McpStatusText.Format(_settings.Mcp, _mcp));
                return;
            case "list":
                foreach (var line in McpInventory.Format(McpInventory.List(_home, _workspace.Root)))
                {
                    Note(line);
                }

                return;
            case "show":
                ShowMcpServer(command);
                return;
            case "approval":
                Note(FormatMcpApproval());
                return;
            case "approval-show":
                Note($"MCP approval  {command.Source}  {Title(ApprovalFor(command.Source!.Value).Value)}");
                return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before changing MCP.");
            return;
        }

        switch (command.Verb)
        {
            case "on" or "off":
                SaveSettings(current => current.WithMcp(command.Verb == "on"));
                await ReconnectMcpForCommandAsync(cancellationToken);
                Note("MCP  " + Title(command.Verb));
                break;
            case "reload":
                await ReconnectMcpForCommandAsync(cancellationToken);
                Note("MCP reloaded");
                break;
            case "enable" or "disable":
                await SetMcpServerEnabledAsync(command, cancellationToken);
                return;
            case "approval-set":
                await SetMcpApprovalAsync(command, cancellationToken);
                return;
        }

        if (_settings.Mcp)
        {
            Note(McpStatusText.Format(_settings.Mcp, _mcp));
        }
    }

    private async Task ReconnectMcpForCommandAsync(CancellationToken cancellationToken)
    {
        await ReloadMcpAsync(cancellationToken);
        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshSlashCommands();
    }

    private void ShowMcpServer(McpCommand command)
    {
        if (!McpInventory.TryFind(_home, _workspace.Root, command.Server!, command.Source, out var entry, out var error)
            || entry is null)
        {
            Error(error);
            return;
        }

        foreach (var line in McpInventory.Format(entry))
        {
            Note(line);
        }

        var live = _mcp.Servers.FirstOrDefault(server => server.Name == entry.Name);
        Note($"State  {(live is null ? "Not connected" : live.Status + ", " + live.ToolCount + (live.ToolCount == 1 ? " tool" : " tools"))}");
        if (!_settings.Mcp)
        {
            Note("MCP is off. Use /mcp on to connect configured servers.");
        }
    }

    private async Task SetMcpServerEnabledAsync(McpCommand command, CancellationToken cancellationToken)
    {
        var enabled = command.Verb == "enable";
        if (!McpInventory.TrySetEnabled(
                _home,
                _workspace.Root,
                command.Server!,
                command.Source,
                enabled,
                out var entry,
                out var changed,
                out var error)
            || entry is null)
        {
            Error(error);
            return;
        }

        if (changed)
        {
            await ReconnectMcpForCommandAsync(cancellationToken);
        }

        Note(changed
            ? $"MCP server {entry.Name}  {(enabled ? "Enabled" : "Disabled")}"
            : $"MCP server {entry.Name} is already {(enabled ? "enabled" : "disabled")}.");
        if (!entry.Effective)
        {
            Note($"The {entry.Source} server '{entry.Name}' is replaced by a Project server of the same name.");
        }

        if (enabled && !_settings.Mcp)
        {
            Note("MCP is off. Use /mcp on to connect configured servers.");
        }
    }

    private async Task SetMcpApprovalAsync(McpCommand command, CancellationToken cancellationToken)
    {
        var policy = ExternalToolTrustPolicy.Parse(command.Policy!);
        var approval = command.Source == McpServerSource.Home
            ? _settings.McpToolApproval.WithHome(policy)
            : _settings.McpToolApproval.WithProject(policy);
        SaveSettings(current => current.WithMcpToolApproval(approval));
        await ReconnectMcpForCommandAsync(cancellationToken);
        Note($"MCP approval  {command.Source}  {Title(policy.Value)}");
    }

    private ExternalToolTrustPolicy ApprovalFor(McpServerSource source) =>
        _settings.McpToolApproval.For(source);

    private string FormatMcpApproval() =>
        $"MCP approval  Home {Title(_settings.McpToolApproval.Home.Value)}, "
        + $"Project {Title(_settings.McpToolApproval.Project.Value)}";

    private void AttachImage(string argument)
    {
        if (!AcceptsSessionImages)
        {
            Error(
                "The selected model and provider do not support image input.");
            return;
        }

        if (!TryParseAttachmentPath(argument, out var file, out var parseError))
        {
            Error(parseError);
            return;
        }

        if (!CurrentResourceInput.TryLoadImageFile(file, out var image, out var path, out var error))
        {
            Error(error);
            return;
        }

        _media.QueueImage(image.Number, CurrentOrigin);
        Note($"Attached  {image.Marker}  {Path.GetFileName(path)}");
    }

    /// <summary>Handles the built-in terminal attachment command, returning staged media or an error.</summary>
    public bool TryHandleAttachmentCommand(string input, out SessionAttachmentPart? attachment, out string error)
    {
        attachment = null;
        error = string.Empty;
        var trimmed = input.Trim();
        if (!SessionCommand.TryParse(trimmed, out var command) || command.Verb != SessionVerb.Attach || OverriddenByPlugin(trimmed))
        {
            return false;
        }

        _recall.Close();
        if (!TryParseAttachmentPath(command.Argument, out var path, out error))
        {
            return true;
        }

        if (ResourceKinds.TryIdentifyAttachment(null, path, out var kind))
        {
            (attachment, error) = TryAttachResourceFile(kind, path);
        }
        else if (TryAttachImageFile(path, out var image, out error))
        {
            attachment = new SessionAttachmentPart(ResourceKind.Image, image!.Number);
        }

        return true;
    }

    private static bool TryParseAttachmentPath(string argument, out string path, out string error)
    {
        path = string.Empty;
        IReadOnlyList<string> paths;
        try
        {
            paths = string.IsNullOrWhiteSpace(argument)
                ? []
                : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }

        if (paths.Count != 1 || string.IsNullOrWhiteSpace(paths[0]))
        {
            error = "Usage: /attach <workspace-file-path>";
            return false;
        }

        path = paths[0];
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Attaches an image file to the unsent draft with the same path
    /// resolution and checks as <c>/attach</c>: an existing file the
    /// workspace resolver accepts, the host size limit, and a PNG, JPEG, GIF,
    /// or WebP signature. The draft rules match <see cref="TryAttachImage"/>:
    /// put the returned trusted marker in the submitted text. Writes nothing
    /// to the transcript.
    /// </summary>
    public bool TryAttachImageFile(string path, out ImageAttachment? image, out string error) =>
        CurrentResourceInput.TryAttachImageFile(path, out image, out error);

    private ResourceInput CurrentResourceInput => new(_media, _workspace, CurrentResourceLimits, CurrentOrigin);

    private ResourceLimits CurrentResourceLimits => new(_settings, _models.Multimodal, AcceptsSessionImages);

    /// <summary>Maximum draft attachment size for the currently selected model and modality.</summary>
    public int GetMaximumAttachmentBytes(ResourceKind kind) => CurrentResourceLimits.GetMaximumAttachmentBytes(kind);

    /// <summary>Stages validated media bytes for the caller's draft.</summary>
    public bool TryAttachResource(
        ResourceKind kind,
        ReadOnlyMemory<byte> bytes,
        string? fileName,
        out (int Number, string MimeType) attachment,
        out string error) =>
        CurrentResourceInput.TryAttachResource(kind, bytes, fileName, out attachment, out error);

    /// <summary>Stages a local audio, video, or document file after applying the workspace path checks.</summary>
    public (SessionAttachmentPart? Attachment, string Error) TryAttachResourceFile(ResourceKind kind, string path) =>
        CurrentResourceInput.TryAttachResourceFile(kind, path);

    /// <summary>Reads copied local media files, with the existing image paste as the fallback.</summary>
    public async Task<IReadOnlyList<SessionAttachmentPart>> PasteClipboardAttachmentsAsync(CancellationToken cancellationToken)
    {
        var paths = await ClipboardImageReader.TryReadFilePathsAsync(cancellationToken);
        var attachments = new List<SessionAttachmentPart>();
        foreach (var path in paths)
        {
            if (ResourceKinds.TryIdentifyAttachment(null, path, out var kind))
            {
                var (attachment, error) = TryAttachResourceFile(kind, path);
                if (attachment is not null)
                {
                    attachments.Add(attachment);
                }
                else
                {
                    Error(error);
                }
            }
            else if (TryAttachImageFile(path, out var image, out _))
            {
                attachments.Add(new SessionAttachmentPart(ResourceKind.Image, image!.Number));
            }
        }

        if (attachments.Count > 0)
        {
            return attachments;
        }

        if (paths.Any(path => ResourceKinds.TryIdentifyAttachment(null, path, out _)))
        {
            return [];
        }

        if (await ClipboardImageReader.TryReadResourceBytesAsync(cancellationToken) is { } media)
        {
            if (media.Bytes is null)
            {
                Error($"The {ResourceKinds.Word(media.Kind)} file exceeds the 20 MiB host limit.");
                return [];
            }

            if (TryAttachResource(media.Kind, media.Bytes, null, out var attachment, out var error))
            {
                return [new SessionAttachmentPart(media.Kind, attachment.Number)];
            }

            Error(error);
            return [];
        }

        var pastedImage = await PasteClipboardImageAsync(cancellationToken);
        return pastedImage is null ? [] : [pastedImage];
    }

    /// <summary>
    /// Reads an image from the system clipboard, attaches it to the draft, and
    /// returns its reference, or null when no image was attached.
    /// </summary>
    private async Task<SessionAttachmentPart?> PasteClipboardImageAsync(
        CancellationToken cancellationToken)
    {
        if (!AcceptsSessionImages)
        {
            Error(
                "The selected model and provider do not support image input.");
            return null;
        }

        var (image, error) = await ClipboardImageReader.TryReadAsync(
            _media.ReserveImageNumber(),
            cancellationToken);
        if (image is null)
        {
            Error(error);
            return null;
        }

        _media.AddImage(image);
        _media.StageImage(image.Number, CurrentOrigin);
        return new SessionAttachmentPart(ResourceKind.Image, image.Number);
    }

    /// <summary>
    /// Attaches image bytes a front end received, such as an upload or a
    /// paste on another machine, to the unsent draft. The bytes are checked
    /// against the host size limit and a PNG, JPEG, GIF, or WebP signature.
    /// The draft rules match a clipboard paste: put the returned trusted
    /// marker in the submitted text, and report draft edits through
    /// <see cref="NotifyDraftChanged"/>.
    /// </summary>
    public bool TryAttachImage(
        ReadOnlyMemory<byte> data,
        out ImageAttachment? image,
        out string error) =>
        CurrentResourceInput.TryAttachImage(data, out image, out error);

    /// <summary>
    /// The image a marker in this session refers to, when the session still
    /// holds it. Child images are not included.
    /// </summary>
    public bool TryGetImage(int number, out ImageAttachment? image) =>
        _media.TryGetImage(number, out image);

    /// <summary>Gets media for a held attachment in the parent session.</summary>
    public (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)? GetAttachment(ResourceKind kind, int number) =>
        _media.GetAttachment(kind, number);

    /// <summary>Gets committed media or the current origin's unqueued draft media.</summary>
    public (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)? GetAttachmentForCurrentOrigin(
        ResourceKind kind, int number, bool includeDraft) =>
        _media.GetAttachmentForOrigin(kind, number, includeDraft, CurrentOrigin, _queue);

    private async Task ChangeToolApprovalAsync(
        string source,
        IReadOnlyList<string> parts,
        CancellationToken cancellationToken)
    {
        if (parts.Count == 1)
        {
            var currentPolicy = source == "home"
                ? _settings.ExternalToolApproval.Home
                : _settings.ExternalToolApproval.Project;
            Note($"Tool approval  {Title(source)} {Title(currentPolicy.Value)}");
            return;
        }

        if (parts.Count != 2)
        {
            WriteToolsUsage();
            return;
        }

        ExternalToolTrustPolicy policy;
        try
        {
            policy = ExternalToolTrustPolicy.Parse(parts[1]);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before changing tool approval.");
            return;
        }

        var approval = source == "home"
            ? _settings.ExternalToolApproval.WithHome(policy)
            : _settings.ExternalToolApproval.WithProject(policy);
        SaveSettings(current => current.WithExternalToolApproval(approval));
        await ReloadExternalToolsAsync(CancellationToken.None);
        PublishPluginEnvironment();
        RebuildExecutors();
        Note($"Tool approval  {Title(source)} {Title(policy.Value)}");
    }

    private async Task ChangeToolLoadingAsync(string command, CancellationToken cancellationToken)
    {
        if (_turnActive)
        {
            Error("Finish the current turn before reloading tools.");
            return;
        }

        if (command != "reload")
        {
            SaveSettings(current => current.WithExternalTools(command == "on"));
        }

        // Only a plain reload may be cancelled: after on or off the saved
        // switch and the loaded catalog must agree.
        if (!await ReloadExternalToolsAsync(cancellationToken, cancellable: command == "reload"))
        {
            return;
        }

        PublishPluginEnvironment();
        RebuildExecutors();
        ReplaceLiveSystem();
        WriteExternalNotes();
        Note(command == "reload" ? "Tools reloaded" : "External tools  " + Title(command));
    }

    private void ChangeBuiltInTools(IReadOnlyList<string> parts)
    {
        var sessionOnly = parts.Count > 1 && parts[1].Equals("session", StringComparison.OrdinalIgnoreCase);
        if (sessionOnly)
        {
            parts = [parts[0], .. parts.Skip(2)];
        }

        var scope = sessionOnly ? "Session" : "Persistently";
        var current = sessionOnly ? _settings.SessionDisabledBuiltInTools : _settings.PersistentDisabledBuiltInTools;
        if (parts.Count == 1
            || parts.Count == 2 && parts[1].Equals("show", StringComparison.OrdinalIgnoreCase))
        {
            Note(FormatBuiltInDisablement(scope, current));
            return;
        }

        if (parts.Count == 3
            && (parts[1].Equals("plan", StringComparison.OrdinalIgnoreCase)
                || parts[1].Equals("work", StringComparison.OrdinalIgnoreCase))
            && parts[2].Equals("show", StringComparison.OrdinalIgnoreCase))
        {
            var showingPlan = parts[1].Equals("plan", StringComparison.OrdinalIgnoreCase);
            Note($"{ScopeLabel(scope)} {(showingPlan ? "Plan" : "Work")} built-in tools  "
                + (string.Join(", ", current.For(showingPlan)) is { Length: > 0 } names
                    ? names
                    : "None"));
            return;
        }

        if (parts.Count != 4
            || !parts[1].Equals("plan", StringComparison.OrdinalIgnoreCase)
                && !parts[1].Equals("work", StringComparison.OrdinalIgnoreCase)
            || !parts[2].Equals("enable", StringComparison.OrdinalIgnoreCase)
                && !parts[2].Equals("disable", StringComparison.OrdinalIgnoreCase))
        {
            Error("Usage: /tools builtin [session] show or /tools builtin [session] plan|work enable|disable <name>.");
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing built-in tools.");
            return;
        }

        string name;
        try
        {
            name = BuiltInToolSelection.Normalize([parts[3]])[0];
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        var planMode = parts[1].Equals("plan", StringComparison.OrdinalIgnoreCase);
        var disabled = current.For(planMode).ToList();
        var disable = parts[2].Equals("disable", StringComparison.OrdinalIgnoreCase);
        var changed = disable
            ? !disabled.Contains(name, StringComparer.Ordinal)
            : disabled.Remove(name);
        if (disable && changed)
        {
            disabled.Add(name);
        }

        if (!changed)
        {
            Note($"Built-in tool {name} is already {(disable ? "disabled" : "enabled")}.");
            return;
        }

        var next = current.With(planMode, disabled);
        if (sessionOnly)
        {
            _settings = _settings.WithSessionDisabledBuiltInTools(next);
        }
        else
        {
            SaveSettings(currentSettings => currentSettings.WithPersistentDisabledBuiltInTools(next));
        }

        RebuildExecutors();
        ReplaceLiveSystem();
        if (sessionOnly)
        {
            SaveSession();
        }

        Note($"{(sessionOnly ? "Session " : string.Empty)}{(planMode ? "Plan" : "Work")} built-in tool {name}  {(disable ? "Disabled" : "Enabled")}");
    }

    private static string ScopeLabel(string scope) =>
        scope == "Session" ? "Session-disabled" : "Persistently disabled";

    private static string FormatBuiltInDisablement(string scope, BuiltInToolDisablement disabled)
    {
        var plan = disabled.Plan.Count == 0 ? "None" : string.Join(", ", disabled.Plan);
        var work = disabled.Work.Count == 0 ? "None" : string.Join(", ", disabled.Work);
        return $"{ScopeLabel(scope)} built-in tools  Plan {plan}  Work {work}";
    }

    private void ShowTools()
    {
        var planDefinitions = _models.Multimodal is null
            ? _planExecutor.Definitions
            : _planMultimodalExecutor.Definitions;
        var workDefinitions = _models.Multimodal is null
            ? _workExecutor.Definitions
            : _workMultimodalExecutor.Definitions;
        Publish(new ToolsListed(ToolCatalogReport.Create(planDefinitions, workDefinitions, _external, _settings)));
    }

    private void ShowStatus(string argument)
    {
        var full = string.Equals(argument, "full", StringComparison.OrdinalIgnoreCase);
        if (argument.Length > 0 && !full)
        {
            Error("Status command must be /status or /status full.");
            return;
        }

        var chrome = CurrentChrome();
        _usage.SetShown(_ledger.Usage, _ledger.CumulativeUsage);

        Publish(new StatusReported(
            new SessionStatus(
                SessionId: _sessionId,
                StartedUtc: chrome.StartedUtc,
                WorkspaceRoot: _workspace.Root,
                PlanMode: _planMode,
                Approval: _approval,
                Thinking: CurrentThinkingStatus(),
                PromptSet: _promptResolution.PromptSet,
                Provider: _settings.Provider.Value,
                Model: _settings.Model,
                ContextWindow: _settings.ContextWindow,
                Usage: _ledger.Usage,
                UserTurns: chrome.UserTurns,
                ModelCalls: chrome.ModelCalls,
                ToolCalls: chrome.ToolCalls,
                QueuedMessages: _queue.Count + _deferredStops.Count,
                Todos: _todos.Count,
                SkillsEnabled: chrome.SkillsEnabled,
                ExternalToolsEnabled: chrome.ExternalToolsEnabled,
                EstimatedTokensEnabled: _settings.EstimatedTokens,
                VerboseToolsEnabled: _settings.VerboseTools,
                VerboseCommandsEnabled: _settings.VerboseCommands,
                VerboseResultsEnabled: _settings.VerboseResults,
                VerboseCallsEnabled: _settings.VerboseCalls,
                VerboseApprovalsEnabled: _settings.VerboseApprovals,
                VerboseThinkingEnabled: _settings.VerboseThinking,
                VerboseReviewEnabled: _settings.VerboseReview,
                PlanTools: chrome.PlanTools,
                WorkTools: chrome.WorkTools,
                ExternalTools: chrome.ExternalTools,
                PluginsEnabled: chrome.PluginsEnabled,
                Plugins: chrome.Plugins,
                CumulativeUsage: _ledger.CumulativeUsage,
                CustomStatusLineEnabled: _settings.StatusLine.Enabled,
                ApprovalModel: _settings.ApprovalModel.Enabled
                    ? ReviewerStatus.Model(_settings, _settings.ApprovalModel)
                    : null,
                ApprovalThinking: _settings.ApprovalModel.Enabled
                    ? ReviewerStatus.Thinking(_settings, _settings.ApprovalModel)
                    : null,
                Retry: DescribeRetry(_settings.Retry),
                ApprovalRetry: DescribeRetry(_settings.ApprovalRetry),
                CompactionModel: SideModelStatus.CompactionText(_settings),
                MicroCompaction: DescribeMicroCompaction(_settings.MicroCompaction),
                GlobalRulesEnabled: chrome.GlobalRulesEnabled,
                ProjectRulesEnabled: chrome.ProjectRulesEnabled,
                ServiceTier: CatalogSlotStatus.For("Tier", _settings.ServiceTier),
                Speed: CatalogSlotStatus.For("Speed", _settings.Speed),
                McpEnabled: chrome.McpEnabled,
                McpServers: chrome.McpServers,
                McpTools: chrome.McpTools,
                ExtendedApprovalModel: _settings.ExtendedApproval.Enabled
                    ? ReviewerStatus.Model(_settings, _settings.ExtendedApproval.Reviewer)
                    : null,
                ExtendedApprovalThinking: _settings.ExtendedApproval.Enabled
                    ? ReviewerStatus.Thinking(_settings, _settings.ExtendedApproval.Reviewer)
                    : null,
                ExtendedApprovalTrigger: _settings.ExtendedApproval.Enabled
                    ? DisplayCase.Token(_settings.ExtendedApproval.Trigger.Value)
                    : null,
                ExtendedApprovalPrimaryReview: _settings.ExtendedApproval.Enabled
                    ? _settings.ExtendedApproval.IncludePrimaryReview
                    : null,
                Mode: _customMode,
                Pending: CurrentPending())
            {
                RequestUsage = full ? Volatile.Read(ref _providerUsage).Snapshot() : null,
                CacheUsage = full ? Volatile.Read(ref _providerUsage).CacheSnapshot().Usage : null,
                CacheBreakdown = full
                    ? SessionCacheBreakdown.From(Volatile.Read(ref _providerUsage).CacheSnapshot().Samples ?? [])
                    : []
            },
            full));
    }

    private static string DescribeRetry(RetrySettings settings)
    {
        if (!settings.Enabled)
        {
            return "Disabled";
        }

        var retries = settings.MaximumRetries == 1 ? "retry" : "retries";
        var initial = settings.InitialDelaySeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var factor = settings.BackoffFactor.ToString("0.###", CultureInfo.InvariantCulture);
        var jitter = (settings.JitterFactor * 100).ToString("0.###", CultureInfo.InvariantCulture);
        var cap = settings.MaximumDelaySeconds.ToString("0.###", CultureInfo.InvariantCulture);
        return $"{settings.MaximumRetries} {retries}, {initial}s base x{factor}, {jitter}% jitter, {cap}s cap";
    }

    private static string? DescribeMicroCompaction(MicroCompactionSettings settings)
    {
        if (!settings.Enabled)
        {
            return null;
        }

        var turns = settings.ProtectTurns == 1 ? "turn" : "turns";
        return "On  "
            + settings.ProtectTurns
            + " "
            + turns
            + ", protect "
            + settings.ProtectTokens
            + ", minimum "
            + settings.MinimumTokens;
    }

    private void WriteToolsUsage()
    {
        Error(
            "Tools command must be /tools, /tools approval, /tools on|off|reload, "
            + "/tools builtin show or /tools builtin plan|work enable|disable <name>, "
            + "/tools enable|disable|show <directory>, "
            + "/tools home|project enable|disable|show <directory>, "
            + "/tools home author|host, or /tools project author|host.");
    }

    private async Task ChangeToolSetAsync(IReadOnlyList<string> parts, CancellationToken cancellationToken)
    {
        if (!CatalogCommand.TryParse(parts, out var command, out var error) || command is null)
        {
            Error(error);
            return;
        }

        if (_turnActive && command.Verb != "show")
        {
            Error("Finish the current turn before reloading tools.");
            return;
        }

        var source = command.Source switch
        {
            "home" => ExternalToolSource.Home,
            "project" => ExternalToolSource.Project,
            _ => (ExternalToolSource?)null
        };
        if (command.Verb == "show")
        {
            if (!ToolSetInventory.TryFind(_home, _workspace.Root, command.DirectoryName, source, out var entry, out error)
                || entry is null)
            {
                Error(error);
                return;
            }

            foreach (var line in ToolSetInventory.Format(entry))
            {
                Note(line);
            }

            if (!_settings.ExternalTools)
            {
                Note(ToolSetInventory.DiscoveryOff);
            }

            return;
        }

        var enabled = command.Verb == "enable";
        if (!ToolSetInventory.TrySetEnabled(
                _home,
                _workspace.Root,
                command.DirectoryName,
                source,
                enabled,
                out var updated,
                out var changed,
                out error)
            || updated is null)
        {
            Error(error);
            return;
        }

        if (changed)
        {
            await ReloadExternalToolsAsync(CancellationToken.None);
            PublishPluginEnvironment();
            RebuildExecutors();
            ReplaceLiveSystem();
            WriteExternalNotes();
        }

        Note(changed
            ? $"Tool set {updated.DirectoryName}  {(enabled ? "Enabled" : "Disabled")}"
            : $"Tool set {updated.DirectoryName} is already {(enabled ? "enabled" : "disabled")}.");
        if (enabled && !_settings.ExternalTools)
        {
            Note(ToolSetInventory.DiscoveryOff);
        }
    }

    private static string Title(string value) =>
        char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();

    private void ReplaceClients()
    {
        var next = CreateClient(_settings);
        IStreamingMultimodalChatClient? multimodal;
        try
        {
            multimodal = CreateMultimodalClient(_settings);
        }
        catch
        {
            _models.ReleaseUnused(next);
            throw;
        }

        ClearFailedRequestRetry();
        _clientView.ReleaseSession();
        _clientView.ReleaseReview();
        _models.ReplaceWork(next, multimodal);
        _models.ClearSideClients();
        BindCompactor();
    }

    private EstimationScope BeginEstimation(HarnessSettings settings, EstimatorSelection? requested = null, bool quiet = false)
    {
        var provider = settings.ActiveProvider;
        var model = PluginModelFacts.Describe(provider, settings.Model, settings.ActiveModel,
            ReferenceEquals(settings, _settings) ? _thinkingEffort.Value : settings.ThinkingEffort.Value,
            settings.ServiceTier, settings.Speed);
        var selection = requested ?? _startupEstimator;
        return new EstimationScope(_home, model, selection, () =>
        {
            if (selection.Type == "plugin")
            {
                return _plugins.Estimators.GetValueOrDefault(selection) ?? _loadedPlugins.Estimators.GetValueOrDefault(selection);
            }

            var factory = _loadedPlugins.EstimatorFactory(provider.Protocol.Value,
                () => _plugins.Clients.FirstOrDefault(client => client.CanCreate(provider.Protocol)));
            return (factory as IProviderTokenEstimator)?.TokenEstimator;
        }, quiet ? static _ => { } : Note);
    }

    public IReadOnlyList<EstimatorSelection> ListEstimators() =>
        Array.AsReadOnly<EstimatorSelection>(
        [
            EstimatorSelection.Default, EstimatorSelection.Classic, new("builtin", "heuristic"), new("builtin", "adaptive"),
            new("auto"), new("provider"), .. _plugins.Estimators.Keys.Union(_loadedPlugins.Estimators.Keys)
        ]);

    private SessionOption EstimatorOption()
    {
        var choices = ListEstimators();
        var saved = _persisted.TokenEstimator;
        var values = choices.Select(item => new SessionOptionValue(item.ToString(), item.ToString(),
            "/estimator " + item)).ToList();
        if (!choices.Contains(saved))
        {
            values.Add(new(saved.ToString(), saved + " (unavailable)", "") { IsSelectable = false });
        }

        return new SessionOption("token_estimator", "Token estimator (next launch)", "model_config",
            saved.ToString(), values.AsReadOnly(), Description: "Changing the estimator requires a restart.");
    }

    public EstimatorStatus GetEstimator()
    {
        using var scope = BeginEstimation(_settings, quiet: true);
        return new(_startupEstimator, _persisted.TokenEstimator, scope.Resolved, _settings.Provider.Value, _settings.Model);
    }

    public EstimatorStatus SetEstimator(EstimatorSelection selection)
    {
        RequireEstimatorIdle();
        if (!ListEstimators().Contains(selection))
        {
            throw new ArgumentException("Unknown token estimator.");
        }

        UpdatePersistedSettings(current => current.WithTokenEstimator(selection));
        PublishChangedChrome();
        PublishOptions();
        return GetEstimator();
    }

    public TokenEstimate EstimateTokens(string text, EstimatorSelection? estimator = null,
        string? provider = null, string? model = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 1_048_576)
        {
            throw new ArgumentException("Text exceeds the estimator limit.");
        }

        if (estimator is not null && !ListEstimators().Contains(estimator))
        {
            throw new ArgumentException("Unknown token estimator.");
        }

        var settings = _settings;
        if (provider is not null || model is not null)
        {
            if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model))
            {
                throw new ArgumentException("Specify both provider and model.");
            }

            try
            {
                var name = new ProviderName(provider);
                _settings.Catalog.GetModelProvider(name, model);
                settings = _settings.WithSelection(name, model);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                throw new ArgumentException("Unknown provider or model.");
            }
        }

        var choice = estimator ?? _startupEstimator;
        using var scope = BeginEstimation(settings, choice, quiet: true);
        var tokens = text.Length == 0 ? 0 : scope.Estimate(text);
        var resolved = tokens is null ? EstimatorSelection.Classic : scope.Resolved;
        return new(tokens ?? TokenEstimator.Classic(text), resolved, settings.Provider.Value, settings.Model,
            choice.ResolveDefault() != EstimatorSelection.Classic && resolved == EstimatorSelection.Classic);
    }

    public EstimatorStatistics GetEstimatorStatistics()
    {
        using var scope = BeginEstimation(_settings, quiet: true);
        return scope.Statistics(reset: false);
    }

    public EstimatorStatistics ResetEstimatorStatistics()
    {
        RequireEstimatorIdle();
        using var scope = BeginEstimation(_settings, quiet: true);
        return scope.Statistics(reset: true);
    }

    private void RequireEstimatorIdle()
    {
        if (SettingsBusy || _compactSource is not null)
        {
            throw new InvalidOperationException("Finish the current operation before changing estimator settings.");
        }
    }

    private void ChangeEstimator(string argument)
    {
        var choices = ListEstimators();
        if (argument.Trim() is "" or "list")
        {
            Publish(new DocumentWritten(EstimatorReport.Build(GetEstimator(), choices)));
            return;
        }

        var selection = choices.FirstOrDefault(item => item.ToString() == argument.Trim());
        if (selection is null)
        {
            Error("Unknown token estimator. Use /estimator list to see the available choices.");
            return;
        }

        SelectEstimator(selection);
    }

    private void SelectEstimator(EstimatorSelection selection)
    {
        try
        {
            SetEstimator(selection);
            Note($"Token estimator on next launch  {selection}");
        }
        catch (InvalidOperationException exception)
        {
            Error(exception.Message);
        }
    }

    private PluginModel CurrentPluginModel() =>
        PluginModelFacts.Describe(
            _settings.ActiveProvider,
            _settings.Model,
            _settings.ActiveModel,
            _thinkingEffort.Value,
            _settings.ServiceTier,
            _settings.Speed);

    private PluginReview CurrentPluginReview() =>
        PluginModelFacts.DescribeReview(
            _settings.ApprovalModel,
            _settings.Catalog);

    /// <summary>
    /// A new client on the session model. Plugin calls stay off the instance
    /// that is streaming the current turn.
    /// </summary>
    private IStreamingChatClient WithModelHooks(IStreamingChatClient client, PluginModelPurpose purpose) =>
        _hooks.HasModelHooks ? new HookedChatClient(client, _hooks, purpose) : client;

    private IStreamingChatClient CreateSideSessionClient() =>
        WithModelHooks(CreateClient(_settings, PluginHttpPurpose.PluginClient), PluginModelPurpose.PluginClient);

    private (IStreamingChatClient Client, IDisposable? Lifetime) OpenTopicClient(HarnessSettings settings)
    {
        var client = CreateClient(settings, PluginHttpPurpose.TopicNaming);
        return (WithModelHooks(client, PluginModelPurpose.TopicNaming), ReferenceEquals(client, _models.Work) ? null : client as IDisposable);
    }

    private IStreamingMultimodalChatClient? CreateSideImageClient()
    {
        var client = CreateMultimodalClient(_settings, PluginHttpPurpose.PluginClient, ResourceKind.Image);
        return client is not null && _hooks.HasModelHooks
            ? new HookedMultimodalClient(client, _hooks, PluginModelPurpose.PluginClient)
            : client;
    }

    private IReadOnlyDictionary<ResourceKind, ResourceDescriber> CreateResourceDescribers()
    {
        var describers = new Dictionary<ResourceKind, ResourceDescriber>();
        foreach (var kind in ResourceKinds.All)
        {
            var resource = _settings.ResourceModels.For(kind);
            if (!resource.Enabled)
            {
                continue;
            }

            var selected = _settings.ForResource(resource);
            var prompt = _prompts.ResourceDescriptions.Single(item => item.Kind == kind);
            var system = prompt.ComposeSystem(DescriptionContext(selected, ResourceKinds.Word(kind)), _placeholders);
            describers[kind] = new ResourceDescriber(
                () => OpenDescriptionClient(kind),
                system,
                SideThinking(resource.ThinkingEffort, selected.ActiveModel).ToReasoningOptions(selected.ActiveModel),
                question => prompt.ComposeUser(question, _placeholders));
        }

        return describers;
    }

    private PromptContext DescriptionContext(HarnessSettings selected, string mode) =>
        PromptContext.Create(
            _workspace.Root,
            selected.Provider.Value,
            selected.Model,
            mode,
            skills: string.Empty,
            instructions: string.Empty,
            sessionId: _sessionId ?? string.Empty,
            approval: _approval.Value,
            directories: DirectoryAccessText.Render(_workspace.Access.Snapshot()));

    private IStreamingMultimodalChatClient OpenDescriptionClient(ResourceKind kind)
    {
        if (_models.Description(kind) is { } existing)
        {
            return existing;
        }

        var client = CreateMultimodalClient(
                _settings.ForResource(_settings.ResourceModels.For(kind)),
                PluginHttpPurpose.ResourceDescription,
                kind)
            ?? throw new InvalidOperationException(
                $"The {ResourceKinds.Word(kind)} model does not accept {ResourceKinds.Word(kind)} input.");
        if (_hooks.HasModelHooks)
        {
            client = new HookedMultimodalClient(client, _hooks, PluginModelPurpose.ResourceDescription);
        }
        _models.AddDescription(kind, client);
        return client;
    }

    private IStreamingChatClient CreateSideReviewClient()
    {
        var approval = _settings.ApprovalModel;
        if (!approval.Enabled || approval.Provider is null || approval.Model is null)
        {
            throw new InvalidOperationException("Review is using the session model.");
        }

        return WithModelHooks(CreateClient(_settings.ForReviewer(approval), PluginHttpPurpose.PluginClient),
            PluginModelPurpose.PluginClient);
    }

    /// <summary>
    /// Finds an account login by id: first-party integrations first, then the
    /// ones loaded plugins contributed, so a plugin cannot replace a built-in one.
    /// </summary>
    private IAuthenticationIntegration? FindIntegration(string id) =>
        _plugins.FindIntegration(id) ?? _loadedPlugins.FindIntegration(id);

    private void ChangeNativeTools(string argument)
    {
        switch (argument.Trim().ToLowerInvariant())
        {
            case "on":
                SelectNativeToolsEnabled(true);
                return;
            case "off":
                SelectNativeToolsEnabled(false);
                return;
            case "":
                ReportNativeTools();
                return;
            default:
                Error("Usage: /native [on|off]");
                return;
        }
    }

    private void SelectNativeToolsEnabled(bool enabled)
    {
        var provider = _settings.Provider;
        ImmutableInterlocked.Update(ref _disabledNativeTools, set => enabled ? set.Remove(provider) : set.Add(provider));
        ReportNativeTools();
    }

    private void ReportNativeTools()
    {
        var provider = _settings.Provider;
        PublishOptions();
        var enabled = !Volatile.Read(ref _disabledNativeTools).Contains(provider);
        var count = _settings.EffectiveNativeTools?.GetArrayLength() ?? 0;
        var active = SelectNativeTools(_settings, PluginHttpPurpose.Turn, false)?.GetArrayLength() ?? 0;
        Note($"Native tools for {provider.Value}: {(enabled ? "on" : "off")} (session). " +
            $"{count} configured for {_settings.Model}, {active} active for main turns.");
    }

    private JsonElement? SelectNativeTools(HarnessSettings settings, PluginHttpPurpose purpose, bool child)
    {
        if (settings.EffectiveNativeTools is not { } tools || tools.GetArrayLength() == 0 ||
            Volatile.Read(ref _disabledNativeTools).Contains(settings.Provider) ||
            _events.Child?.NativeToolsDisabled == true)
        {
            return null;
        }

        return NativeToolSettings.Allows(settings, purpose, child) ? tools : null;
    }

    private ProviderRequestContext CaptureProviderRequest(HarnessSettings settings, PluginHttpPurpose purpose)
    {
        if (purpose == PluginHttpPurpose.Turn && _insideApprovalPolicy.Value)
        {
            purpose = PluginHttpPurpose.Review;
        }

        var auxiliary = purpose != PluginHttpPurpose.Turn;
        var ledger = Volatile.Read(ref _providerUsage);
        var parent = ledger.SessionId;
        var child = _events.Child?.Document.Id;
        var scope = auxiliary ? "Auxiliary" : child is null ? "Main" : "Child";
        var request = new ActivitySample("request", DateTimeOffset.UtcNow)
        {
            Scope = scope, Provider = settings.Provider.Value, Model = settings.Model, Purpose = purpose.ToString(),
            ChildId = child, TurnId = _events.TurnId, Tier = settings.ServiceTier, Speed = settings.Speed,
            Thinking = ReferenceEquals(settings, _settings) ? _thinkingEffort.Value : settings.ThinkingEffort.Value
        };
        var start = Stopwatch.GetTimestamp();
        return new ProviderRequestContext(
            child ?? parent,
            child is null ? null : parent,
            usage =>
            {
                ledger.Record(request with { DurationTicks = Stopwatch.GetElapsedTime(start).Ticks }, usage);
                PublishCacheUsage();
            },
            IsAuxiliary: auxiliary)
        {
            TurnIdentity = auxiliary ? null : _events.Child?.TurnIdentity ?? ledger.TurnIdentity,
            NativeTools = SelectNativeTools(settings, purpose, child is not null),
            ReportAttachmentUpload = auxiliary ? null : uploading =>
                PublishToolEvent(new ActivityChanged(uploading ? SessionActivity.Uploading : SessionActivity.WaitingForModel))
        };
    }

    private IStreamingChatClient CreateClient(HarnessSettings settings, PluginHttpPurpose purpose = PluginHttpPurpose.Turn)
    {
        if (!_credentials.TryOpen(settings.ActiveProvider, FindIntegration, out var credential, out var error))
        {
            throw new InvalidOperationException(error);
        }

        credential = WithInferenceHooks(credential, settings, purpose);
        IStreamingChatClient Wrap(IStreamingChatClient inner) =>
            _hooks.HasInferenceHooks ? new InferenceChatClient(inner, credential.InferenceHooks!) : inner;

        ProviderRequestContext RequestContext() => CaptureProviderRequest(settings, purpose);
        if (_loadedPlugins.TryCreateOverrideClient(settings, credential, RequestContext, out var overridden)
            && overridden is not null)
        {
            return Wrap(overridden);
        }

        try
        {
            return Wrap(_plugins.CreateClient(settings, credential, RequestContext));
        }
        catch (NotSupportedException) when (
            _loadedPlugins.TryCreateClient(settings, credential, RequestContext, out var client) && client is not null)
        {
            return Wrap(client);
        }
    }

    private IStreamingMultimodalChatClient? CreateMultimodalClient(
        HarnessSettings settings,
        PluginHttpPurpose purpose = PluginHttpPurpose.Turn,
        ResourceKind? kind = null)
    {
        if (!_credentials.TryOpen(settings.ActiveProvider, FindIntegration, out var credential, out var error))
        {
            throw new InvalidOperationException(error);
        }

        var declared = kind is { } requested
            ? ResourceKinds.Accepts(settings.ActiveModel, requested)
            : ResourceKinds.All.Any(candidate => ResourceKinds.Accepts(settings.ActiveModel, candidate));
        if (!declared)
        {
            return null;
        }

        credential = WithInferenceHooks(credential, settings, purpose, kind);
        ProviderRequestContext RequestContext() => CaptureProviderRequest(settings, purpose);
        var protocol = settings.ActiveProvider.Protocol;
        IStreamingMultimodalChatClient? client;
        if (!_loadedPlugins.OverridesProtocol(settings)
            && _plugins.Clients.Any(factory => factory.CanCreate(protocol)))
        {
            client = _plugins.CreateMultimodalClient(
                settings, credential, RequestContext, _fileRequests);
        }
        else
        {
            client = _loadedPlugins.CreateMultimodal(settings, credential, RequestContext);
        }
        if (client is null)
        {
            return null;
        }

        var supported = kind is { } inputKind
            ? client.Capabilities.Inputs.Any(input => input.Modality == ResourceKinds.Modality(inputKind))
            : SupportsImageInput(settings, client)
                || ResourceKinds.All.Any(candidate => ResourceKinds.AcceptsInline(candidate, settings.ActiveModel, client.Capabilities));
        if (supported)
        {
            return _hooks.HasInferenceHooks ? new InferenceMultimodalClient(client, credential.InferenceHooks!) : client;
        }

        DisposeClient(client);
        return null;
    }

    private ProviderCredential WithInferenceHooks(
        ProviderCredential credential,
        HarnessSettings settings,
        PluginHttpPurpose purpose,
        ResourceKind? resource = null) =>
        credential with
        {
            InferenceHooks = new PluginHttpHooks(
                () => Volatile.Read(ref _hooks), () => CaptureHttpContext(settings, purpose, resource))
        };

    private PluginHttpContext CaptureHttpContext(
        HarnessSettings settings, PluginHttpPurpose purpose, ResourceKind? resource)
    {
        var sessionId = Volatile.Read(ref _providerUsage).SessionId;
        var child = _events.Child?.Document.Id;
        if (purpose == PluginHttpPurpose.Turn && _insideApprovalPolicy.Value)
        {
            purpose = PluginHttpPurpose.Review;
        }

        return new PluginHttpContext(
            settings.Provider.Value,
            settings.Model,
            settings.ActiveProvider.Protocol.Value,
            purpose,
            child ?? sessionId,
            child is null ? null : sessionId)
        {
            Mode = child is null ? CurrentModeName() : EffectiveChildPlanMode ? ModeCatalog.Plan : ModeCatalog.Work,
            ResourceKind = resource is { } kind ? ResourceKinds.Word(kind) : null,
            SessionThinking = _thinkingEffort.Value,
            ServiceTier = settings.ServiceTier,
            Speed = settings.Speed,
            ContextWindow = settings.ContextWindow,
            MaxOutputTokens = settings.MaxOutputTokens
        };
    }

    private bool AcceptsSessionImages => SupportsImageInput(_settings, _models.Multimodal);

    private static bool SupportsImageInput(HarnessSettings settings, IStreamingMultimodalChatClient? client) =>
        settings.ActiveModel.ImageInput
        && client?.Capabilities.Inputs.Any(input => input.Modality == ContentModality.Image) == true;

    private void DisposeClient()
    {
        ClearFailedRequestRetry();
        _clientView.ReleaseSession();
        _clientView.ReleaseReview();
        _models.Dispose();
    }

    private static void DisposeClient(IStreamingChatClient? client)
    {
        (client as IDisposable)?.Dispose();
    }

    private static void DisposeClient(IStreamingMultimodalChatClient? client)
    {
        (client as IDisposable)?.Dispose();
    }

    private async Task ChangeDirectoryAsync(string argument, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            Note(_workspace.Root);
            return;
        }

        if (WorkspaceChangeBlocked())
        {
            return;
        }

        if (!_workspace.TryResolve(argument, out var candidate, out var error))
        {
            Error(error);
            return;
        }

        await EnterWorkspaceAsync(candidate, cancellationToken);
    }

    private async Task ChangeSpaceAsync(string argument, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(argument))
        {
            Error("Space command must be /space.");
            return;
        }

        if (WorkspaceChangeBlocked())
        {
            return;
        }

        string space;
        try
        {
            space = OperatorSpace.EnsureCreated(_home);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error("Operator space could not be created.");
            return;
        }

        if (string.Equals(space, _workspace.Root, StringComparison.Ordinal))
        {
            Note("Workspace  " + _workspace.Root);
            return;
        }

        await EnterWorkspaceAsync(space, cancellationToken);
    }

    private bool WorkspaceChangeBlocked()
    {
        if (!_turnActive && _compactSource is null)
        {
            return false;
        }

        Error("Finish the current turn before changing workspace.");
        return true;
    }

    /// <summary>
    /// Switches to <paramref name="candidate"/> with the same trust and reload
    /// path as <c>/cd</c>. The current workspace returns without a reload.
    /// </summary>
    private async Task<bool> EnterWorkspaceAsync(
        string candidate,
        CancellationToken cancellationToken)
    {
        if (string.Equals(candidate, _workspace.Root, StringComparison.Ordinal))
        {
            return true;
        }

        if (!await ConfirmWorkspaceAsync(candidate, cancellationToken))
        {
            Note("Staying in " + _workspace.Root);
            return false;
        }

        await RebindPluginSessionAsync(
            async () =>
            {
                await ApplyWorkspaceAsync(candidate);
                SeedWorkspaceDefaults();
            },
            cancellationToken);
        await ReconnectMcpAsync(cancellationToken);
        SaveSession();
        RefreshChrome();
        Note("Workspace  " + _workspace.Root);
        return true;
    }

    /// <summary>
    /// Reloads workspace-owned catalogs after the root has changed.
    /// The caller ends the plugin session before this and starts it after.
    /// The loads cannot be cancelled once the root has moved.
    /// </summary>
    private async Task ApplyWorkspaceAsync(string candidate)
    {
        _workspace.Access.Clear();
        _workspace.SetRoot(candidate);
        ReloadSkills();
        await ReloadPluginsAsync(CancellationToken.None);
        await ReloadExternalToolsAsync(CancellationToken.None);
        PublishPluginEnvironment();
        ReloadPrompts();
        ReloadModes(announce: true);
        WritePluginNotes();
        WriteExternalNotes();
    }

    private async Task<bool> ChangeTrustAsync(string argument, CancellationToken cancellationToken)
    {
        var command = argument.Trim().ToLowerInvariant();
        if (command.Length == 0)
        {
            ShowTrust();
            return false;
        }

        if (command is not ("on" or "off" or "forget"))
        {
            Error("Trust command must be /trust, /trust on|off, or /trust forget.");
            return false;
        }

        var trustRoot = _trust.TrustRoot(_workspace.Root);
        if (command == "forget")
        {
            if (OperatorSpace.Is(_home, trustRoot))
            {
                Note("The operator space stays trusted.");
                return false;
            }

            _trust.Forget(_workspace.Root);
            Note("Forgot  " + trustRoot);
            return false;
        }

        var enabled = command == "on";
        SaveSettings(current => current.WithWorkspaceTrust(enabled));
        Note("Workspace trust  " + (enabled ? "on" : "off"));
        if (!enabled || _trust.Contains(_workspace.Root))
        {
            return false;
        }

        var accepted = await _frontEnd.Trust.ConfirmAsync(
            new WorkspaceTrustRequest(_workspace.Root, trustRoot),
            cancellationToken);
        if (!accepted)
        {
            return true;
        }

        _trust.Remember(_workspace.Root);
        Note("Trusted  " + trustRoot);
        return false;
    }

    private void ShowTrust()
    {
        Note("Workspace trust  " + (_settings.WorkspaceTrust ? "on" : "off"));
        Note("Trust root  " + _trust.TrustRoot(_workspace.Root));
        Note("Trusted  " + (_trust.Contains(_workspace.Root) ? "yes" : "no"));
    }

    /// <summary>
    /// Returns false when the operator declines, without recording that decline.
    /// </summary>
    private async Task<bool> ConfirmWorkspaceAsync(
        string workspaceRoot,
        CancellationToken cancellationToken)
    {
        if (!_settings.WorkspaceTrust)
        {
            return true;
        }

        var trustRoot = _trust.TrustRoot(workspaceRoot);
        if (_trust.Contains(workspaceRoot))
        {
            return true;
        }

        var accepted = await _frontEnd.Trust.ConfirmAsync(
            new WorkspaceTrustRequest(workspaceRoot, trustRoot),
            cancellationToken);
        if (!accepted)
        {
            return false;
        }

        _trust.Remember(workspaceRoot);
        return true;
    }

    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

    private bool CancelSignIn()
    {
        var source = Volatile.Read(ref _signInSource);
        if (source is null)
        {
            return false;
        }

        try
        {
            source.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            // The sign-in ended between the read and the cancel.
            return false;
        }
    }

    private async Task SignInAsync(string argument, CancellationToken cancellationToken)
    {
        if (_frontEnd.CreateLoginInteraction is null)
        {
            Error("Signing in needs a screen on this machine. Run crystal login <provider> in a terminal.");
            return;
        }

        var words = AccountCommandArguments.Parse(argument, allowNoBrowser: true);
        if (words.Error is not null)
        {
            Error(words.Error);
            return;
        }

        if (words.Provider.Length == 0)
        {
            Publish(new DocumentWritten(AccountCompletions.Document(_settings.Catalog, _credentials, "login")));
            return;
        }

        if (_turnActive || _compacting)
        {
            Error("Sign in when no turn is running.");
            return;
        }

        if (!AccountSignIn.TryFind(_settings.Catalog, words.Provider, out var provider, out var error))
        {
            Error(error);
            return;
        }

        // The operator's cancel and the time limit are separate so the message can say which ended it.
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var timeout = new CancellationTokenSource(SignInTimeout);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancelled.Token, timeout.Token);
        await _operatorGate.WaitAsync(cancellationToken);
        Volatile.Write(ref _signInSource, cancelled);
        try
        {
            await new AccountSignIn(_credentials, FindIntegration).LoginAsync(
                provider,
                _frontEnd.CreateLoginInteraction(provider.Name.Value, !words.NoBrowser),
                both.Token);
            Note($"Signed in to {provider.Name.Value}.");
        }
        catch (AuthenticationFailedException exception)
        {
            Error(exception.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (timeout.IsCancellationRequested)
            {
                Error("Signing in timed out.");
            }
            else
            {
                Note("Signing in was cancelled.");
            }
        }
        finally
        {
            Volatile.Write(ref _signInSource, null);
            _operatorGate.Release();
            RefreshSlashCommands();
        }
    }

    private async Task SignOutAsync(string argument, CancellationToken cancellationToken)
    {
        var words = AccountCommandArguments.Parse(argument, allowNoBrowser: false);
        if (words.Error is not null)
        {
            Error(words.Error);
            return;
        }

        if (words.Provider.Length == 0)
        {
            Publish(new DocumentWritten(AccountCompletions.Document(_settings.Catalog, _credentials, "logout")));
            return;
        }

        if (!AccountSignIn.TryFind(_settings.Catalog, words.Provider, out var provider, out var error))
        {
            Error(error);
            return;
        }

        var result = await new AccountSignIn(_credentials, FindIntegration).LogoutAsync(provider, cancellationToken);
        RefreshSlashCommands();
        if (!result.Removed)
        {
            Note($"{provider.Name.Value} had no saved login.");
            return;
        }

        Note($"Signed out of {provider.Name.Value}. Requests to it fail until you sign in again.");
        if (result.Warning is not null)
        {
            Note(result.Warning);
        }
    }

    private async Task ChangeThemeAsync(string argument, CancellationToken cancellationToken)
    {
        var name = argument.Trim();
        if (TryReloadTheme(name))
        {
            return;
        }

        if (name.Length == 0)
        {
            if (SettingsBusy || _frontEnd.ChooseThemeAsync is null)
            {
                ShowTheme();
                return;
            }

            await _operatorGate.WaitAsync(cancellationToken);
            try
            {
                name = await _frontEnd.ChooseThemeAsync(ThemeCatalog.Names(_home), _settings.Theme, cancellationToken) ?? string.Empty;
            }
            finally
            {
                _operatorGate.Release();
            }

            if (name.Length == 0)
            {
                // Cancelled: the picker has already restored the saved theme on screen.
                return;
            }
        }

        ApplyTheme(name);
    }

    private bool TryReloadTheme(string argument)
    {
        if (!argument.Equals("reload", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_frontEnd.ReloadTheme is null)
        {
            Error("Theme reload requires the terminal.");
        }
        else if (_frontEnd.ReloadTheme(_settings.Theme) is { } error)
        {
            Error(error);
        }
        else
        {
            Note("Theme reloaded  " + _settings.Theme);
        }

        return true;
    }

    private void ShowTheme() =>
        Note("Theme  " + _settings.Theme + "\nAvailable  " + string.Join(", ", ThemeCatalog.Names(_home)));

    private void ApplyTheme(string name)
    {
        if (!ThemeCatalog.Exists(_home, name))
        {
            Error("Theme not found  " + name + ". Use /theme to list the available themes.");
            return;
        }

        SaveSettings(current => current.WithTheme(name));
        PublishPreferences();
        Note("Theme  " + _settings.Theme);
    }

    private PromptContext CurrentPromptContext()
    {
        var directories = DirectoryAccessText.Render(_workspace.Access.Snapshot());
        var context = PromptContext.Create(
            _workspace.Root,
            _settings.Provider.Value,
            _settings.Model,
            CurrentModeName(),
            skills: string.Empty,
            instructions: _prompts.Instructions + (directories.Length == 0 ? string.Empty : "\n\n" + directories),
            sessionId: _sessionId,
            approval: _approval.Value,
            directories: directories,
            disabledTools: BuiltInToolSelection.Format(
                _settings.DisabledBuiltInTools.For(_planMode)))
            .WithSkillCatalog(_skills);
        return context with { WorkspaceInstructions = _prompts.Instructions };
    }

    private string CurrentSystemText()
    {
        var custom = CurrentCustomMode();
        var composed = custom is not null
            ? ModePrompt.Compose(custom, CurrentPromptContext(), _placeholders)
            : _planMode
                ? _prompts.ComposePlan(CurrentPromptContext(), _placeholders)
                : _prompts.ComposeWork(CurrentPromptContext(), _placeholders);
        return ApplyPluginPrompt(composed, CurrentModeName());
    }

    private ModeDefinition? CurrentCustomMode() =>
        _customMode is null ? null : _modes.Find(_customMode);

    private string CurrentReviewSystemText() =>
        ApplyPluginPrompt(
            _prompts.ComposeReview(CurrentPromptContext().WithMode("review"), _placeholders),
            "review");

    private PromptBinding CurrentPromptBinding(PromptContext context) =>
        new(context, Placeholders: _placeholders);

    private string ApplyPluginPrompt(string text, string mode) =>
        _hooks.FinishPrompt(mode, _prompts.Instructions, text);

    private bool TryReloadPromptFiles(IReadOnlyList<string> tokens, string command)
    {
        if (tokens.Count != 1)
        {
            Error("Usage: " + command);
            return false;
        }

        if (SettingsBusy)
        {
            RefuseCommand(command);
            return false;
        }

        var hadFailedRequest = _retryFailedRequest is not null;
        ReloadPrompts(refreshDependents: true);
        if (hadFailedRequest)
        {
            Note("The previous failed model request is no longer available through /retry.");
        }

        return true;
    }

    private void ReloadPrompts(bool refreshDependents = false)
    {
        _promptResolution = ResolvePrompts();
        _prompts = _promptResolution.Prompts;
        ReplaceLiveSystem();
        if (refreshDependents)
        {
            RebuildExecutors();
            RefreshSlashCommands();
        }

        WritePromptNotes();
    }

    private PromptResolution ResolvePrompts() =>
        _promptStore.Resolve(
            _workspace.Root,
            _settings.PromptSetOverride,
            _settings.UsePromptAttachments,
            _settings.PromptAttachments,
            _settings.RuleFiles);

    private bool IsForcedAttachment(string name)
    {
        foreach (var forced in _settings.PromptAttachments)
        {
            if (string.Equals(forced, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private CompactionLimits CurrentLimits() => LimitsFor(_settings);

    private CompactionLimits LimitsFor(HarnessSettings settings, HarnessSettings? summaryModel = null)
    {
        var writer = summaryModel is null
            ? SummaryWriter(settings)
            : (Math.Min(summaryModel.ContextWindow, settings.ContextWindow), summaryModel.ActiveModel.MaxTokens, true);
        return new CompactionLimits(
            settings.ContextWindow,
            settings.ActiveModel.MaxTokens,
            settings.CompactionThreshold,
            summaryWindow: writer.Window,
            reservedOutputTokens: settings.ReservedOutputTokens,
            summaryMaxTokens: writer.MaxTokens,
            useSummaryMaxTokens: writer.UseMaxTokens,
            summaryOutputTokens: settings.SummaryOutputTokens);
    }

    private async Task CompactForcedAsync(CompactionScope scope, CancellationToken cancellationToken)
    {
        using var estimation = BeginEstimation(_settings);
        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before compacting.");
            return;
        }

        await RunCompactionAsync(
            _transcript,
            silentSkip: false,
            cancellationToken,
            manual: true,
            scope);
    }

    private async Task CompactIfNeededAsync(TurnResult result, CancellationToken cancellationToken)
    {
        using var estimation = BeginEstimation(_settings);
        var pruned = Microcompact(_transcript);
        var changed = !ReferenceEquals(pruned, _transcript);
        if (changed)
        {
            _contextAnchor = null;
            _transcript.Clear();
            _transcript.AddRange(pruned);
            BindReviewConversation();
            RememberCompactedUsage();
            SaveSession();
        }

        var usage = changed ? null : result.Usage ?? _ledger.Usage;
        if (!NeedsCompaction(_transcript, usage, _contextAnchor))
        {
            return;
        }

        await RunCompactionAsync(
            _transcript,
            silentSkip: true,
            cancellationToken);
    }

    private async Task<CompactionOutcome> CompactRoundAsync(
        IReadOnlyList<ChatItem> transcript,
        CancellationToken cancellationToken)
    {
        // Stay on the turn's list. A pruned copy would miss assistant and tool
        // messages added later in this round, and returning that same list
        // would let the turn clear the source it then copies from.
        _parentModelContext = transcript;
        _reviewContext.Conversation = transcript;
        var current = Microcompact(transcript);
        var changed = !ReferenceEquals(current, transcript);
        if (changed)
        {
            _contextAnchor = null;
            _recall.Close();
        }

        if (!NeedsCompaction(
                current,
                changed || _parentContextEstimated ? null : _usage.ShownUsage(),
                _contextAnchor))
        {
            return changed
                ? new CompactionOutcome([.. current], CompactionKind.Pruned)
                : new CompactionOutcome(transcript, CompactionKind.Unchanged);
        }

        var outcome = await RunCompactionAsync(
            current,
            silentSkip: true,
            cancellationToken);
        if (outcome.Kind == CompactionKind.Unchanged)
        {
            Error("Session is too large to compact.");
            return new CompactionOutcome(transcript, CompactionKind.Exhausted);
        }

        return outcome;
    }

    private bool NeedsCompaction(
        IReadOnlyList<ChatItem> transcript,
        TokenUsage? reportedUsage,
        ContextAnchor? anchor = null) =>
        ContextAccountant.ShouldCompact(transcript, anchor, reportedUsage, CurrentLimits());

    private async Task<CompactionOutcome> RunCompactionAsync(
        IReadOnlyList<ChatItem> transcript,
        bool silentSkip,
        CancellationToken cancellationToken,
        bool manual = false,
        CompactionScope scope = CompactionScope.Retained)
    {
        CompactionOutcome outcome;
        var compactSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _compactSource = compactSource;
        _compacting = true;
        _recall.Close();
        var compactionId = "compaction-" + Interlocked.Increment(ref _compactions).ToString(System.Globalization.CultureInfo.InvariantCulture);
        Publish(new CompactionStarted(compactionId, manual));
        try
        {
            Note("Compacting context...");
            SetActivity(SessionActivity.Compacting);
            EnsureCompactionClient();
            outcome = await _compactor.CompactAsync(
                transcript,
                _todos.Format(),
                CurrentLimits(),
                compactSource.Token,
                scope);
        }
        catch (OperationCanceledException)
        {
            Publish(new CompactionFinished(compactionId, "cancelled", null));
            throw;
        }
        catch
        {
            Publish(new CompactionFinished(compactionId, "failed", null));
            throw;
        }
        finally
        {
            if (ReferenceEquals(_compactSource, compactSource))
            {
                _compactSource = null;
            }

            SetActivity(_turnActive ? SessionActivity.WaitingForModel : SessionActivity.Idle);
            // A canceled model call can resume inside Cancel(). Disposing the
            // source there deadlocks: Dispose waits for Cancel to finish.
            await Task.Yield();
            compactSource.Dispose();
            _compacting = false;
        }

        if (outcome.Kind == CompactionKind.Applied || outcome.Kind == CompactionKind.Pruned)
        {
            _events.RecordCompaction(TokenEstimator.Items(transcript), TokenEstimator.Items(outcome.Transcript));
            // The retained tail can keep the anchor even though compaction or
            // pruning reduced the context counted by the report.
            _contextAnchor = null;
            var summary = string.IsNullOrWhiteSpace(outcome.Summary) ? null : outcome.Summary;
            var printSummary = ShouldPrintSummary(manual) && summary is not null;
            if (summary is not null)
            {
                // _archive.Commit skips system messages, so the summary is
                // recorded here for fork, resume, and export to replay it.
                // The display setting decides only whether it is drawn.
                _archive.Record(new ChatMessage(ChatRole.System, summary));
            }

            if (ReferenceEquals(transcript, _transcript))
            {
                ClearFailedRequestRetry();
                _transcript = [.. outcome.Transcript];
                BindReviewConversation();
                RememberCompactedUsage();
                SaveSession();
            }
            else
            {
                var input = TokenEstimator.Items(outcome.Transcript);
                ShowUsage(new TokenUsage(input, 0), _usage.ShownCumulative());
            }

            PublishChangedChrome();
            var status = outcome.Kind == CompactionKind.Applied ? "completed" : "pruned";
            Note(outcome.Kind == CompactionKind.Applied
                ? "Compacted context"
                : "Pruned old tool outputs; no summary generated");
            Publish(new CompactionFinished(compactionId, status, summary, printSummary));
            if (printSummary)
            {
                Note(outcome.Summary!);
            }

            return outcome;
        }

        if (outcome.Kind == CompactionKind.Exhausted)
        {
            Publish(new CompactionFinished(compactionId, "failed", null));
            Error("Session is too large to compact.");
            return outcome;
        }

        Publish(new CompactionFinished(compactionId, "unchanged", null));
        if (!silentSkip)
        {
            Note("Nothing earlier to compact");
        }

        return outcome;
    }

    private bool ShouldPrintSummary(bool manual) =>
        manual
            ? _settings.ShowCompactionSummary
            : _settings.ShowAutomaticCompactionSummary;

    /// <summary>Updates a saved session's classification. Null restores the configured default.</summary>
    public string? MoveSession(string id, SessionCategory? category)
    {
        if (id != _sessionId)
        {
            return _sessionStore.Move(id, category);
        }

        // This session already owns the lock. Keep subsequent checkpoints in sync.
        lock (_childGate)
        {
            lock (_usageGate)
            {
                if (!_sessionStore.TryLoad(id, out var document) || document.Id != id)
                {
                    return "Session no longer available.";
                }

                document.Category = SessionStore.CategoryValue(category);
                _sessionStore.SavePreservingTimestamps(document);
                _category = document.Category;
                return null;
            }
        }
    }

    private void RecordSessionActivity(string outcome) =>
        _providerUsage.Activities.Record(new ActivitySample("session", DateTimeOffset.UtcNow)
        {
            Name = _entrySource, Outcome = outcome
        });

    private void SaveSession()
    {
        lock (_childGate)
        {
            lock (_usageGate)
            {
                var document = CreateDocument();
                _sessionStore.Save(document);
                Volatile.Write(ref _savedCacheUsage, document.CacheUsage);
            }
        }
    }

    /// <summary>
    /// Saves the running turn so a killed process or power loss loses at
    /// most the model round or tool batch in flight. A failed checkpoint is
    /// reported once and does not fail the turn; the turn-end save still
    /// runs and reports its own failure.
    /// </summary>
    private void CheckpointSession()
    {
        try
        {
            SaveSession();
            _checkpointFailed = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!_checkpointFailed)
            {
                _checkpointFailed = true;
                Note("Session checkpoint could not be saved");
            }
        }
    }

    private void CommitTurnItems(IReadOnlyList<ChatItem> items)
    {
        _archive.Commit(items);
        CheckpointSession();
    }

    private SessionDocument CreateDocument()
    {
        var (archiveSnapshot, referencedMarkers) = _archive.SnapshotWithReferences(_transcript);
        var (topic, topicSource) = _topicNaming.Snapshot();
        var children = _children.Snapshot().ToList();
        var document = new SessionDocument
        {
            Id = _sessionId,
            Workspace = _workspace.Root,
            PlanMode = _planMode,
            Mode = _customMode,
            Access = _workspace.Access.Snapshot(),
            DisabledBuiltInTools = SessionMapper.WriteDisabledBuiltInTools(_settings.SessionDisabledBuiltInTools),
            CreatedUtc = _sessionCreatedUtc,
            Items = TranscriptCodec.Write(_turnActive ? SessionCheckpoint.CompleteCalls(_parentModelContext ?? _transcript, children) : _transcript),
            Archive = TranscriptCodec.Write(_turnActive ? SessionCheckpoint.CompleteCalls(archiveSnapshot, children) : archiveSnapshot),
            AttachmentMarkersTagged = true,
            Attachments =
            [
                .. SessionMapper.WriteAttachments(
                    _media.ImageSnapshot().Values.Where(image => referencedMarkers.Contains((ResourceKind.Image, image.Number))),
                    _media.ResourceSnapshot().Where(pair => referencedMarkers.Contains(pair.Key))),
                .. _media.Unavailable.Where(attachment => referencedMarkers.Contains(
                    (attachment.Kind, attachment.Number)))
            ],
            Todos = SessionMapper.WriteTodos(_todos.Snapshot()),
            Metrics = _events.Metrics,
            Children = children,
            Topic = topic,
            Source = _sessionSource,
            Category = _category,
            TopicSource = topicSource,
            Pursue = PursuePersistence.Write(_pursue)
        };
        PopulateStats(document);
        return document;
    }

    private void PopulateStats(SessionDocument document)
    {
        var cache = Volatile.Read(ref _providerUsage).CacheSnapshot();
        document.UserTurns = _ledger.UserTurns + (_turnActive ? 1 : 0);
        document.ModelCalls = _turnActive && _sharedBudget is not null ? _turnModelCallsBaseline + _sharedBudget.ModelCalls : _ledger.ModelCalls;
        document.ToolCalls = _turnActive && _sharedBudget is not null ? _turnToolCallsBaseline + _sharedBudget.ToolCalls : _ledger.ToolCalls;
        document.Usage = SessionMapper.WriteUsage(_turnActive ? _usage.ShownUsage() : _ledger.Usage);
        document.CumulativeUsage = SessionMapper.WriteUsage(_turnActive ? _usage.CheckpointTotal(_ledger) : _ledger.CumulativeUsage);
        document.Activities = cache.Activities;
        document.ReasoningStats = new SessionReasoningStats(_usage.ReasoningTokens);
        document.CacheUsage = cache.Usage;
        document.CacheUsageSamples = cache.Samples;
    }

    private void BeginNewSession()
    {
        ClearFailedRequestRetry();
        var nextSessionId = ClaimFreshSession();
        _workspace.Access.Clear();
        var hadSessionDisablement = _settings.SessionDisabledBuiltInTools.All().Count > 0;
        _settings = _settings.WithSessionDisabledBuiltInTools(new BuiltInToolDisablement());
        DiscardQueue();
        _sideQuestions.Clear(announce: true);
        _topicNaming.Reset(null, byOperator: false);
        Publish(new ImageHistoryInvalidated());
        _sessionId = nextSessionId;
        _sessionSource = _entrySource;
        _category = null;
        Volatile.Write(ref _providerUsage, new ProviderUsageLedger(_sessionId));
        Volatile.Write(ref _savedCacheUsage, null);
        _sessionCreatedUtc = DateTimeOffset.UtcNow;
        _transcript = [new ChatMessage(ChatRole.System, CurrentSystemText())];
        _archive.Replace([]);

        _media.Clear();
        _resourceTrimmer.Reset();
        _children.Clear();
        ReleaseChildClients();
        _ledger.Clear();
        _events.RestoreMetrics(null, _providerUsage.Activities);
        RecordSessionActivity("created");
        _usage.ReasoningTokens = null;
        _todos.Clear();
        _pursue = null;
        BindReviewConversation();
        if (hadSessionDisablement)
        {
            RebuildExecutors();
        }

        SeedWorkspaceDefaults();
        SaveSession();
        ShowTodos();
        ShowPursue();
    }

    private async Task ResumeSessionAsync(
        string argument,
        CancellationToken cancellationToken)
    {
        if (!ResumeRequest.TryParse(
                argument,
                _workspace.Root,
                _sessionStore,
                out var request,
                out var error))
        {
            Error(error);
            return;
        }

        switch (request.Target)
        {
            case ResumeRequest.Kind.Session:
                await ResumeLoadedAsync(request.Value, cancellationToken);
                return;
            case ResumeRequest.Kind.CurrentWorkspace:
                await ResumeListedAsync(
                    _workspace.Root,
                    listWorkspace: false,
                    "No session for this workspace",
                    adoptWorkspace: false,
                    cancellationToken);
                return;
            case ResumeRequest.Kind.Workspace:
                await ResumeNamedWorkspaceAsync(request.Value!, cancellationToken);
                return;
            case ResumeRequest.Kind.AllWorkspaces:
                await ResumeListedAsync(
                    workspaceRoot: null,
                    listWorkspace: true,
                    "No sessions",
                    adoptWorkspace: true,
                    cancellationToken);
                return;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(argument),
                    request.Target,
                    "Resume target is not supported.");
        }
    }

    private async Task ResumeNamedWorkspaceAsync(
        string workspaceRoot,
        CancellationToken cancellationToken)
    {
        if (HasConversation())
        {
            SaveSession();
        }

        if (!await ConfirmWorkspaceAsync(workspaceRoot, cancellationToken))
        {
            Note("Staying in " + _workspace.Root);
            return;
        }

        var available = _sessionStore.List(workspaceRoot);
        if (available.Count == 0)
        {
            Error("No session for this workspace");
            return;
        }

        var chosen = await _frontEnd.Sessions.ChooseAsync(
            available,
            _sessionId,
            listWorkspace: false,
            _sessionStore.IsLocked,
            MoveSession,
            cancellationToken);
        if (chosen is null)
        {
            return;
        }

        if (!SessionResume.TryLoad(
                _sessionStore,
                workspaceRoot,
                chosen,
                out var document,
                out var error))
        {
            Error(error);
            return;
        }

        await EnterWorkspaceAndResumeAsync(workspaceRoot, document, cancellationToken);
    }

    private async Task ResumeListedAsync(
        string? workspaceRoot,
        bool listWorkspace,
        string emptyMessage,
        bool adoptWorkspace,
        CancellationToken cancellationToken)
    {
        if (HasConversation())
        {
            SaveSession();
        }

        var available = _sessionStore.List(workspaceRoot);
        if (available.Count == 0)
        {
            Error(emptyMessage);
            return;
        }

        var chosen = await _frontEnd.Sessions.ChooseAsync(
            available,
            _sessionId,
            listWorkspace,
            _sessionStore.IsLocked,
            MoveSession,
            cancellationToken);
        if (chosen is null)
        {
            return;
        }

        if (!SessionResume.TryLoad(
                _sessionStore,
                _workspace.Root,
                chosen,
                out var document,
                out var error))
        {
            Error(error);
            return;
        }

        if (adoptWorkspace)
        {
            if (string.IsNullOrWhiteSpace(document.Workspace)
                || !_workspace.TryResolve(document.Workspace, out var candidate, out _))
            {
                Error("Session workspace is not a directory.");
                return;
            }

            await EnterWorkspaceAndResumeAsync(candidate, document, cancellationToken);
            return;
        }

        await FinishResumeAsync(document, cancellationToken);
    }

    /// <summary>
    /// Enters <paramref name="candidate"/> and restores <paramref name="document"/>
    /// inside one plugin-session rebind when the directory changes.
    /// </summary>
    private async Task EnterWorkspaceAndResumeAsync(
        string candidate,
        SessionDocument document,
        CancellationToken cancellationToken)
    {
        if (string.Equals(candidate, _workspace.Root, StringComparison.Ordinal))
        {
            await FinishResumeAsync(document, cancellationToken);
            return;
        }

        if (!await ConfirmWorkspaceAsync(candidate, cancellationToken))
        {
            Note("Staying in " + _workspace.Root);
            return;
        }

        if (!TryClaimSession(document.Id!))
        {
            Error(SessionResume.InUseMessage(document.Id!));
            return;
        }

        await RebindPluginSessionAsync(
            async () =>
            {
                await ApplyWorkspaceAsync(candidate);
                Note("Workspace  " + _workspace.Root);
                ApplyResume(document);
            },
            cancellationToken);
        await ReconnectMcpAsync(cancellationToken);
    }

    /// <summary>
    /// Connects the servers for the current workspace and rebuilds the tool
    /// executors so the model sees the new tools.
    /// </summary>
    private async Task ReconnectMcpAsync(CancellationToken cancellationToken)
    {
        await ReloadMcpAsync(cancellationToken);
        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshSlashCommands();
    }

    private async Task ResumeLoadedAsync(string? id, CancellationToken cancellationToken)
    {
        if (!SessionResume.TryLoad(
                _sessionStore,
                _workspace.Root,
                id,
                out var document,
                out var error))
        {
            Error(error);
            return;
        }

        await FinishResumeAsync(document, cancellationToken);
    }

    private async Task FinishResumeAsync(SessionDocument document, CancellationToken cancellationToken)
    {
        if (!TryClaimSession(document.Id!))
        {
            Error(SessionResume.InUseMessage(document.Id!));
            return;
        }

        await RebindPluginSessionAsync(() => ApplyResume(document), cancellationToken);
    }

    /// <summary>
    /// Makes <paramref name="id"/> the session this process holds and releases
    /// the previous claim. False leaves the current claim untouched.
    /// </summary>
    private bool TryClaimSession(string id)
    {
        if (_sessionLock is not null && string.Equals(_sessionLock.Id, id, StringComparison.Ordinal))
        {
            SavePendingCacheUsage();
            return true;
        }

        if (!_sessionStore.TryLock(id, out var claimed))
        {
            return false;
        }

        try
        {
            SavePendingCacheUsage();
        }
        catch
        {
            claimed.Dispose();
            throw;
        }

        _sessionLock?.Dispose();
        _sessionLock = claimed;
        return true;
    }

    private void SavePendingCacheUsage()
    {
        if (_sessionLock is not null
            && !ReferenceEquals(Volatile.Read(ref _savedCacheUsage), Volatile.Read(ref _providerUsage).CacheSnapshot().Usage))
        {
            SaveSession();
        }
    }

    /// <summary>
    /// Claims a new session id, retrying on the unlikely clash with a held one.
    /// </summary>
    private string ClaimFreshSession()
    {
        while (true)
        {
            var id = SessionStore.NewId();
            if (TryClaimSession(id))
            {
                return id;
            }
        }
    }

    private void ApplyResume(SessionDocument document)
    {
        _sideQuestions.Clear(announce: true);
        ApplyDocument(document, preserveLiveCache: string.Equals(document.Id, _sessionId, StringComparison.Ordinal));
        DiscardQueue();
        PresentResume();
    }

    private async Task ForkSessionAsync(string argument, CancellationToken cancellationToken)
    {
        SessionDocument source;
        if (string.IsNullOrWhiteSpace(argument))
        {
            if (!HasConversation())
            {
                Error("Nothing to fork.");
                return;
            }

            source = CreateDocument();
            _sessionStore.Save(source);
            Volatile.Write(ref _savedCacheUsage, source.CacheUsage);
        }
        else if (!SessionResume.TryLoad(
                     _sessionStore,
                     _workspace.Root,
                     argument,
                     out source,
                     out var error))
        {
            Error(error);
            return;
        }

        var sourceId = source.Id!;
        await RebindPluginSessionAsync(
            () =>
            {
                _sideQuestions.Clear(announce: true);
                ApplyDocument(SessionFork.Create(
                    source,
                    ClaimFreshSession(),
                    _workspace.Root,
                    DateTimeOffset.UtcNow), forked: true);
                _pursue = null;
                SeedWorkspaceDefaults();
                SaveSession();
                RefreshChrome();
                ShowUsage(_ledger.Usage, _ledger.CumulativeUsage);
                Publish(new HistoryReplayed(_archive.Snapshot()));
                _events.ResetCache();
                PublishCacheUsage();
                ShowTodos();
                ShowPursue();
                Note($"Forked  {sourceId}  ->  {_sessionId}");
            },
            cancellationToken);
    }

    private void ShowSessions(string argument)
    {
        var includeAll = string.Equals(argument, "all", StringComparison.OrdinalIgnoreCase);
        if (!includeAll && !string.IsNullOrWhiteSpace(argument))
        {
            Error("Usage: /sessions [all]");
            return;
        }

        var sessions = _sessionStore.List(includeAll ? null : _workspace.Root);
        if (sessions.Count == 0)
        {
            Note(includeAll ? "No sessions" : "No sessions for this workspace");
            return;
        }

        Note(SessionListText.Format(sessions, _sessionId, includeAll));
    }

    private void ShowStats(string argument)
    {
        if (!SessionStatsArguments.TryParse(argument, out var options, out var error))
        {
            Error(error);
            return;
        }

        Publish(new StatsReported(CompileStats(options, sessionOnly: false), options.IncludeAllWorkspaces));
    }

    /// <summary>Read statistics without submitting a command or publishing a report.</summary>
    public SessionStatsPage GetStats(string? scope = null, int? days = null, int? topTools = null,
        string? kind = null, int? offset = null, int? limit = null)
    {
        scope ??= "current";
        if (scope is not ("session" or "current" or "all"))
        {
            throw new ArgumentException("scope must be session, current or all.", nameof(scope));
        }

        if (kind is not (null or "session" or "turn" or "request" or "round" or "retry" or "tool" or "agent" or "compaction"))
        {
            throw new ArgumentException("Unknown activity kind.", nameof(kind));
        }

        if (days is <= 0 or > 36500 || topTools is <= 0 or > 100 || offset is < 0 || limit is <= 0 or > 500)
        {
            throw new ArgumentException("days must be 1-36500, topTools 1-100, offset non-negative and limit 1-500.");
        }

        var options = new SessionStatsArguments(scope == "all", days, topTools ?? SessionStatsArguments.DefaultTopTools);
        var report = CompileStats(options, scope == "session");
        var rows = report.Activities.Where(row => kind is null || row.Key.Kind == kind)
            .OrderByDescending(row => row.Key.Day)
            .ThenBy(row => row.Key.Workspace, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Kind, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Scope, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Provider, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Model, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Purpose, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Name, StringComparer.Ordinal)
            .ThenBy(row => row.Key.Outcome, StringComparer.Ordinal).ToList();
        var start = offset ?? 0;
        var size = limit ?? 100;
        return new SessionStatsPage(scope, report with { Activities = [] },
            rows.Skip(start).Take(size).ToList().AsReadOnly(), start, size, rows.Count);
    }

    private SessionStatsReport CompileStats(SessionStatsArguments options, bool sessionOnly)
    {
        var workspaceRoot = options.IncludeAllWorkspaces ? null : _workspace.Root;
        var now = DateTimeOffset.UtcNow;
        return SessionStatsCompiler.Compile(
            ReadStatsSessions(),
            now,
            options.WindowDays,
            options.TopTools);

        IEnumerable<SessionDocument> ReadStatsSessions()
        {
            if (sessionOnly)
            {
                yield return ActiveDocument();
                yield break;
            }

            var currentListed = false;
            DateTimeOffset? cutoff = options.WindowDays is int days ? now.AddDays(-days) : null;
            foreach (var (id, document) in _sessionStore.ReadForStats(workspaceRoot, cutoff))
            {
                if (id == _sessionId)
                {
                    currentListed = true;
                    yield return ActiveDocument(document.UpdatedUtc);
                }
                else
                {
                    yield return document;
                }
            }

            // A session not yet checkpointed may already have reported usage.
            if (!currentListed && (_usage.ReasoningTokens.HasValue || Volatile.Read(ref _providerUsage).CacheSnapshot().Usage is not null))
            {
                yield return ActiveDocument();
            }
        }

        SessionDocument ActiveDocument(DateTimeOffset? updatedUtc = null)
        {
            lock (_childGate)
            {
                lock (_usageGate)
                {
                    // Stats need only tool names, never message bodies or attachment payloads.
                    var active = new SessionDocument
                    {
                        Id = _sessionId, Workspace = _workspace.Root, CreatedUtc = _sessionCreatedUtc, UpdatedUtc = updatedUtc,
                        Archive = _archive.Snapshot().OfType<ToolCall>()
                            .Select(call => new SessionItemDocument { Kind = "tool_call", Name = call.Name }).ToList(),
                        Children = _children.Snapshot().ToList()
                    };
                    PopulateStats(active);
                    return active;
                }
            }
        }
    }

    private void ApplyDocument(SessionDocument document, bool preserveLiveCache = false, bool forked = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ClearFailedRequestRetry();
        var access = (document.Access ?? []).ToArray();
        if (!DirectoryAccessPolicy.TryValidateSaved(access, out var accessError))
        {
            throw new ArgumentException(accessError, nameof(document));
        }

        _workspace.Access.Clear();
        foreach (var rule in access)
        {
            // Keep the authorized canonical root, not a newly retargeted symlink.
            _workspace.Access.Set(Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.Path)), rule.Mode,
                rule.SourcePath is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.SourcePath)));
        }

        Publish(new ImageHistoryInvalidated());
        _settings = _settings.WithSessionDisabledBuiltInTools(
            SessionMapper.ReadDisabledBuiltInTools(document.DisabledBuiltInTools));
        _sessionId = document.Id!;
        _sessionSource = forked ? _entrySource : document.Source;
        _category = forked ? null : document.Category;
        if (preserveLiveCache)
        {
            Volatile.Write(ref _providerUsage, Volatile.Read(ref _providerUsage).NextTurn());
        }
        else
        {
            Volatile.Write(ref _providerUsage, new ProviderUsageLedger(_sessionId, document.CacheUsage, document.CacheUsageSamples, document.Activities));
            Volatile.Write(ref _savedCacheUsage, document.CacheUsage);
        }
        _sessionCreatedUtc = document.CreatedUtc ?? DateTimeOffset.UtcNow;
        _topicNaming.Reset(
            SessionTopic.Normalize(document.Topic),
            string.Equals(document.TopicSource, "operator", StringComparison.Ordinal),
            attempted: !_settings.TopicModel.NameOnResume);
        _planMode = document.PlanMode;
        _customMode = null;
        if (!string.IsNullOrWhiteSpace(document.Mode))
        {
            var saved = _modes.Find(document.Mode);
            if (saved is null)
            {
                _planMode = false;
                _pendingModeNote = $"Mode '{document.Mode.Trim()}' is not available; using Work.";
            }
            else
            {
                _planMode = false;
                _customMode = saved.Name;
            }
        }

        var legacyImageNumbers = document.AttachmentMarkersTagged ? null : document.Attachments
            .Where(static attachment => attachment is not null && attachment.Kind == ResourceKind.Image)
            .Select(static attachment => attachment.Number)
            .ToHashSet();
        _transcript = TranscriptCodec.Read(document.Items, legacyImageNumbers);
        _archive.Replace(document.Archive is null
            ? _transcript
            : TranscriptCodec.Read(document.Archive, legacyImageNumbers));
        var (availableImages, availableResources) = _sessionStore.ReadAttachments(document.Attachments);
        _media.Restore(document, availableImages, availableResources);
        _resourceTrimmer.Reset();
        ReplaceLiveSystem();

        _todos.Clear();
        _todos.Replace(SessionMapper.ReadTodos(document.Todos));
        _pursue = PursuePersistence.Read(document.Pursue);
        _children = new ChildSessionStore(document.Children);
        _ledger.Restore(
            Math.Max(0, document.UserTurns),
            Math.Max(0, document.ModelCalls),
            Math.Max(0, document.ToolCalls),
            SessionMapper.ReadUsage(document.Usage),
            SessionMapper.ReadUsage(document.CumulativeUsage));
        _events.RestoreMetrics(document.Metrics, _providerUsage.Activities);
        RecordSessionActivity(forked ? "forked" : "resumed");
        _usage.ReasoningTokens = SessionMapper.ReadReasoningStats(document);
        _queue.Clear();
        BindReviewConversation();
        RebuildExecutors();
    }

    private void PresentResume()
    {
        RefreshChrome();
        ShowUsage(_ledger.Usage, _ledger.CumulativeUsage);
        Publish(new HistoryReplayed(_archive.Snapshot()));
        _events.ResetCache();
        PublishCacheUsage();
        Note("Resumed  " + _sessionId);
        FlushModeNote();
        if (_media.Unavailable.Count > 0)
        {
            Note(
                $"{_media.Unavailable.Count} saved attachment(s) unavailable; "
                + "session text remains available.");
        }

        ShowTodos();
        ShowPursue();
    }

    private void ReplaceLiveSystem()
    {
        if (_transcript.Count == 0)
        {
            return;
        }

        if (_transcript[0] is ChatMessage system
            && system.Role == ChatRole.System
            && !CompactionSelection.IsSummary(system))
        {
            _transcript[0] = new ChatMessage(ChatRole.System, CurrentSystemText());
        }
    }

    private void RememberCompactedUsage()
    {
        // The ledger still holds the pre-compaction report. Turn end and
        // save read it, so it must carry the estimate or CTX jumps back.
        var estimate = TokenEstimator.Items(_transcript);
        _parentContextEstimated = true;
        _ledger.ReplaceUsage(new TokenUsage(estimate, 0));
        ShowUsage(_ledger.Usage, _ledger.CumulativeUsage);
        Publish(new ContextEstimated(estimate));
    }

    private bool HasConversation() =>
        TranscriptCodec.HasConversation(_transcript)
        || TranscriptCodec.HasConversation(_archive.Snapshot());

    private void PublishToolEvent(SessionEvent value) => _events.PublishToolEvent(value);

    private void RebuildExecutors()
    {
        ClearFailedRequestRetry();
        var approvalPrompt = new ChildApprovalPrompt(_approvals, _events, _operatorGate);
        var question = _questions;
        var reviewer = new ModelApprovalReviewer(
            WithModelHooks(ReviewerClient(), PluginModelPurpose.Review),
            CurrentReviewSystemText(),
            ReviewerReasoning(),
            request => ApprovalReviewPrompt.UserText(
                request,
                CurrentPromptBinding(CurrentPromptContext().WithMode("review")),
                _prompts.ReviewUser,
                _prompts.AttachmentsFor(PromptNames.ReviewUser)),
            _settings.ApprovalRetry.ToOptions());
        var policy = new ApprovalPolicy(
            _approval,
            _workspace,
            _grants,
            approvalPrompt,
            reviewer,
            _reviewContext,
            [.. _plugins.Classifiers, .. _loadedPlugins.Classifiers, _external.Classifier, _mcp.Classifier],
            _skills,
            _external.AutomaticTools,
            (call, classification) => _hooks.OnApproval(call, classification),
            CreateExtendedReviewer(),
            _loadedPlugins.ReadOnlyNetworkTools)
        {
            Report = PublishToolEvent
        };
        var options = new ToolExecutionOptions(ToolExecutionMode.Serial, 1);
        var childPlanTools = WorkspaceCatalog.CreatePlan(_workspace, new TodoList(), question, _plugins, _skills,
            _external, _loadedPlugins, _settings.DisabledBuiltInTools.Plan,
            McpPlanTools(), CreateResourceDescribers(), WebTools()).Definitions
            .Select(tool => tool.Name)
            .Concat(ViewResourceTool.Names).ToHashSet(StringComparer.Ordinal);
        async ValueTask<ToolInvocationDecision> DecideAsync(ToolCall call, CancellationToken token)
        {
            await _approvalQueue.WaitAsync(token);
            var previous = _reviewContext.Conversation;
            try
            {
                token.ThrowIfCancellationRequested();
                if (_events.Child is not null && EffectiveChildPlanMode && !childPlanTools.Contains(call.Name))
                {
                    _events.RecordRejection(call.CallId);
                    PublishToolEvent(new ApprovalDecisionReported(call.CallId, "policy", "deny", "parent_plan"));
                    return ToolInvocationDecision.Reject(new ToolOutput("This tool is outside the parent Plan ceiling.", ToolResultStatus.Failure));
                }
                if (_events.Child?.Conversation is { } conversation)
                {
                    _reviewContext.Conversation = conversation;
                }
                // The default reviewer reuses the session client.
                _insideApprovalPolicy.Value = true;
                var decision = await policy.DecideAsync(call, token);
                if (decision.Action == ToolInvocationAction.Reject)
                {
                    _events.RecordRejection(call.CallId);
                }
                return decision;
            }
            finally
            {
                _reviewContext.Conversation = previous;
                _approvalQueue.Release();
            }
        }
        _childPolicy = DecideAsync;
        var describers = CreateResourceDescribers();
        var workExecutor = new CallScreeningExecutor(new ToolExecutor(
            WithTask(WorkspaceCatalog.CreateWork(
                _workspace,
                _todos,
                question,
                _plugins,
                _skills,
                _external,
                _settings.BashTimeoutSeconds,
                _loadedPlugins,
                _backgroundTasks,
                _settings.DisabledBuiltInTools.Work,
                McpWorkTools(),
                describers,
                WebTools()), planMode: false),
            options,
            DecideAsync,
            HarnessExceptionMapper.MapAsync));
        var planExecutor = new CallScreeningExecutor(new ToolExecutor(
            WithTask(WorkspaceCatalog.CreatePlan(
                _workspace,
                _todos,
                question,
                _plugins,
                _skills,
                _external,
                _loadedPlugins,
                _settings.DisabledBuiltInTools.Plan,
                McpPlanTools(),
                describers,
                WebTools()), planMode: true),
            options,
            DecideAsync,
            HarnessExceptionMapper.MapAsync));
        var customExecutors = new Dictionary<string, (IToolExecutor, IMultimodalToolExecutor)>(StringComparer.Ordinal);
        foreach (var mode in _modes.Definitions)
        {
            var customText = new CallScreeningExecutor(new ToolExecutor(
                CreateCustomCatalog(mode, question, describers),
                options,
                DecideAsync,
                HarnessExceptionMapper.MapAsync));
            customExecutors[mode.Name] = (
                new TaskBatchExecutor(new PluginToolExecutor(customText, _hooks)),
                new PluginMultimodalExecutor(
                    new HybridMultimodalToolExecutor(
                        new TaskBatchExecutor(customText),
                        CreateCustomMultimodalTools(mode, question),
                        DecideAsync),
                    _hooks));
        }

        _customExecutors = customExecutors;
        _workExecutor = new TaskBatchExecutor(new PluginToolExecutor(workExecutor, _hooks));
        _planExecutor = new TaskBatchExecutor(new PluginToolExecutor(planExecutor, _hooks));
        _workMultimodalExecutor = new PluginMultimodalExecutor(
            new HybridMultimodalToolExecutor(
                new TaskBatchExecutor(workExecutor),
                CreateMultimodalTools(question, HostToolCatalog.Work),
                DecideAsync),
            _hooks);
        _planMultimodalExecutor = new PluginMultimodalExecutor(
            new HybridMultimodalToolExecutor(
                new TaskBatchExecutor(planExecutor),
                CreateMultimodalTools(question, HostToolCatalog.Plan),
                DecideAsync),
            _hooks);
        PublishChangedChrome();
    }

    // A mode that can change files draws plugin, external, and MCP tools from
    // the Work catalogs. Any other mode draws them from Plan, so a tool with a
    // Write + Workspace floor does not appear in a read-only mode. The Work
    // disabled list applies to every custom mode.
    private ToolCatalog CreateCustomCatalog(
        ModeDefinition mode, IUserPrompt question,
        IReadOnlyDictionary<ResourceKind, ResourceDescriber> describers)
    {
        var disabled = _settings.DisabledBuiltInTools.Work;
        var baseCatalog = mode.HasWriteTools
            ? WorkspaceCatalog.CreateWork(_workspace, _todos, question, _plugins, _skills, _external,
                _settings.BashTimeoutSeconds, _loadedPlugins, _backgroundTasks, disabled, McpWorkTools(), describers, WebTools())
            : WorkspaceCatalog.CreatePlan(_workspace, _todos, question, _plugins, _skills, _external,
                _loadedPlugins, disabled, McpPlanTools(), describers, WebTools());
        var catalog = new ToolCatalog(mode.Select(baseCatalog));
        return mode.Lists(TaskTool.ToolName)
            ? WithTask(catalog, planMode: true, disabled)
            : catalog;
    }

    private IReadOnlyList<IMultimodalTool> CreateCustomMultimodalTools(ModeDefinition mode, IUserPrompt question)
    {
        var tools = CreateMultimodalTools(
            question,
            mode.HasWriteTools ? HostToolCatalog.Work : HostToolCatalog.Plan,
            _settings.DisabledBuiltInTools.Work);
        return [.. tools.Where(tool => !ExternalToolNames.IsReserved(tool.Definition.Name) || mode.Lists(tool.Definition.Name))];
    }

    private IReadOnlyList<IMultimodalTool> CreateMultimodalTools(
        IUserPrompt prompt,
        HostToolCatalog catalog,
        IReadOnlyList<string>? disabledBuiltInTools = null)
    {
        if (_models.Multimodal is null)
        {
            return [];
        }

        var tools = new List<IMultimodalTool>();
        if (AcceptsSessionImages)
        {
            tools.AddRange(_plugins.CreateMultimodalTools(_workspace, _todos, prompt, catalog));
            tools.AddRange(catalog == HostToolCatalog.Plan ? _mcp.PlanMultimodalTools : _mcp.WorkMultimodalTools);
            switch (catalog)
            {
                case HostToolCatalog.Plan:
                    tools.AddRange(_loadedPlugins.PlanMultimodalTools);
                    tools.AddRange(_external.PlanMultimodalTools);
                    break;
                case HostToolCatalog.Work:
                    tools.AddRange(_loadedPlugins.WorkMultimodalTools);
                    tools.AddRange(_external.WorkMultimodalTools);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(catalog));
            }
        }

        tools.AddRange(ViewResourceTool.ForSession(_workspace, _settings.ActiveModel, _models.Multimodal.Capabilities));
        var replaced = _loadedPlugins.Replacements.Apply(tools, catalog).ToList();
        var disabled = disabledBuiltInTools ?? _settings.DisabledBuiltInTools.For(catalog == HostToolCatalog.Plan);
        if (disabled.Count > 0)
        {
            replaced.RemoveAll(tool =>
                BuiltInToolSelection.Includes(
                    disabled,
                    tool.Definition.Name));
        }

        return replaced;
    }

    private IReadOnlyList<ITool> McpPlanTools() =>
        [.. _mcp.PlanTools, .. PlanResourceTools()];

    private IReadOnlyList<ITool> McpWorkTools() =>
        [.. _mcp.WorkTools, .. _mcp.ResourceTools];

    // Plan only offers what a server asked to put there, so the shared
    // resource pair appears in Plan only when some server did.
    private IReadOnlyList<ITool> PlanResourceTools() =>
        _mcp.Tools.Any(tool => tool.InPlan) ? _mcp.ResourceTools : [];

    private void ChangeSkills(string argument)
    {
        var command = argument.Trim().ToLowerInvariant();
        if (command.Length == 0)
        {
            ShowSkills();
            return;
        }

        if (command is not ("on" or "off" or "reload"))
        {
            Error("Skills command must be /skills or /skills on|off|reload.");
            return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before changing skills.");
            return;
        }

        if (command != "reload")
        {
            SaveSettings(current => current.WithSkills(command == "on"));
        }

        ReloadSkills();
        RebuildExecutors();
        ReplaceLiveSystem();
        Note(command == "reload" ? "Skills reloaded" : "Skills  " + Title(command));
    }

    /// <summary>
    /// The built-in search providers, followed by in-process and disk plugins.
    /// The first provider registered for a name takes precedence.
    /// </summary>
    private IReadOnlyList<IWebSearchBackend> WebBackends() =>
    [
        .. _builtInSearchBackends.Concat(_plugins.SearchBackends).Concat(_loadedPlugins.SearchBackends)
            .DistinctBy(static backend => backend.Name, StringComparer.Ordinal)
    ];

    private static void ValidateBuiltInSearchBackends(IReadOnlyList<IWebSearchBackend> builtInSearchBackends)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var backend in builtInSearchBackends)
        {
            ArgumentNullException.ThrowIfNull(backend);
            if (!WebToolSettings.IsValidName(backend.Name)
                || backend.Name != backend.Name.Trim().ToLowerInvariant()
                || !names.Add(backend.Name))
            {
                throw new ArgumentException(
                    $"Invalid or duplicate built-in search provider '{backend.Name}'.", nameof(builtInSearchBackends));
            }
        }
    }

    private IReadOnlyList<string> WebBackendNames() =>
        [.. WebBackends().Select(static backend => backend.Name)];

    private void ShowWeb() =>
        Note(WebToolArguments.Format(_settings.WebTools, WebBackendNames()));

    /// <summary>The key variable wins over <c>web-credentials.json</c>.</summary>
    private static string? WebKey(WebCredentialStore credentials, IWebSearchBackend backend) =>
        backend.KeyVariable is { Length: > 0 } variable
        && Environment.GetEnvironmentVariable(variable) is { } value
        && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : credentials.Find(backend.Name);

    private void ShowWebProviders()
    {
        var credentials = new WebCredentialStore(_home);
        Publish(new DocumentWritten(WebCompletions.Document(
            _settings.WebTools,
            WebBackends(),
            backend => WebKey(credentials, backend) is not null)));
    }

    /// <summary>
    /// <c>/web</c>. A choice made during a turn waits for the next one: the
    /// running turn keeps the tools it started with, and the new choice builds
    /// a new tool catalog when the turn is collected.
    /// </summary>
    private void ChangeWeb(string argument)
    {
        if (!WebToolArguments.TryParse(argument, out var action, out var names, out var error))
        {
            Error(error);
            return;
        }

        if (action == WebToolArguments.Action.Show)
        {
            ShowWeb();
            return;
        }

        if (action == WebToolArguments.Action.Providers)
        {
            ShowWebProviders();
            return;
        }

        var available = WebBackendNames();
        var unknown = names.FirstOrDefault(name => !available.Contains(name, StringComparer.Ordinal));
        if (unknown is not null)
        {
            Error($"Unknown web search provider '{unknown}'. Available: {string.Join(", ", available)}.");
            return;
        }

        var current = _pendingWeb ?? _settings.WebTools;
        var next = action switch
        {
            WebToolArguments.Action.On => current.WithEnabled(true),
            WebToolArguments.Action.Off => current.WithEnabled(false),
            WebToolArguments.Action.Provider => current.WithProvider(names[0]),
            WebToolArguments.Action.FallbackOn => current.WithFallback(true),
            WebToolArguments.Action.FallbackOff => current.WithFallback(false),
            _ => current.WithFallbackOrder(names)
        };

        if (SettingsBusy)
        {
            if (next == _settings.WebTools)
            {
                _pendingWeb = null;
                KeepActive("Web tools  unchanged");
                return;
            }

            _pendingWeb = next;
            Deferred("Web tools  " + DescribeWebChange(action, names));
            return;
        }

        ApplyWebTools(next);
        Note("Web tools  " + DescribeWebChange(action, names));
    }

    private void ApplyWebTools(WebToolSettings next)
    {
        SaveSettings(current => current.WithWebTools(next));
        RebuildExecutors();
        ReplaceLiveSystem();
        RefreshChrome();
    }

    private static string DescribeWebChange(WebToolArguments.Action action, IReadOnlyList<string> names) =>
        action switch
        {
            WebToolArguments.Action.On => "on",
            WebToolArguments.Action.Off => "off",
            WebToolArguments.Action.Provider => "provider " + names[0],
            WebToolArguments.Action.FallbackOn => "fallback on",
            WebToolArguments.Action.FallbackOff => "fallback off",
            _ => "fallback order " + string.Join(", ", names)
        };

    /// <summary>
    /// The web tools for a new catalog. They capture the settings in force
    /// now, so a call that already started is not changed by a later choice.
    /// </summary>
    private IReadOnlyList<ITool> WebTools()
    {
        if (!_settings.WebTools.Enabled)
        {
            return [];
        }

        var backends = WebBackends();
        if (backends.Count == 0)
        {
            return [new WebFetchTool()];
        }

        var credentials = new WebCredentialStore(_home);
        return
        [
            new WebSearchTool(backends, _settings.WebTools, backend => WebKey(credentials, backend)),
            new WebFetchTool()
        ];
    }

    private void ShowSkills()
    {
        if (!_settings.Skills)
        {
            Note("Skills  off. Turn them on with /skills on.");
            return;
        }

        if (_skills is null || _skills.Count == 0)
        {
            Note("Skills  none found");
            return;
        }

        var root = _workspace.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var rows = _skills.Items
            .Select(skill => (IReadOnlyList<string>)
            [
                skill.Name,
                skill.Location.StartsWith(root, StringComparison.Ordinal) ? "Project" : "Home",
                skill.Description
            ])
            .ToArray();
        Publish(new DocumentWritten(new TranscriptDocument(
            $"Skills  {_skills.Count} available",
            [new TranscriptDocumentBlock("table", ["Name", "Source", "Description"], rows, [], 0)])));
    }

    private void ReloadSkills()
    {
        _skills = _settings.Skills
            ? _skillDiscovery.Collect(_workspace.Root)
            : null;
    }

    /// <summary>
    /// Loads operator tool sets off the calling thread so a front end keeps
    /// drawing, and reports each set as it starts. Returns false when a
    /// <paramref name="cancellable"/> reload was interrupted; the previous
    /// catalog then stays loaded.
    /// </summary>
    private async Task<bool> ReloadExternalToolsAsync(
        CancellationToken cancellationToken,
        bool cancellable = false)
    {
        if (!_settings.ExternalTools)
        {
            _external = ExternalCatalog.Empty;
            return true;
        }

        var approval = _settings.ExternalToolApproval;
        var reserved = _loadedPlugins.ToolNames;
        SetActivity(SessionActivity.LoadingTools);
        try
        {
            var loaded = await LoadOffThreadAsync(
                token => ExternalCatalog.Load(
                    _home,
                    _workspace,
                    enabled: true,
                    approval,
                    _toolHost,
                    reserved,
                    name => Publish(new LoadingProgressed(LoadingKind.ToolSet, name)),
                    token),
                cancellable,
                cancellationToken);
            if (loaded is null)
            {
                return false;
            }

            _external = loaded;
            return true;
        }
        finally
        {
            SetActivity(SessionActivity.Idle);
        }
    }

    /// <summary>
    /// Runs a catalog load on the thread pool. A cancellable load can be
    /// stopped by <see cref="TryInterrupt"/> between items and returns null.
    /// </summary>
    private async Task<T?> LoadOffThreadAsync<T>(
        Func<CancellationToken, T> load,
        bool cancellable,
        CancellationToken cancellationToken)
        where T : class
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (cancellable)
        {
            Volatile.Write(ref _loadSource, source);
        }

        try
        {
            return await Task.Run(() => load(source.Token), source.Token);
        }
        catch (OperationCanceledException) when (cancellable && !cancellationToken.IsCancellationRequested)
        {
            Note("Reload cancelled. The previous catalog stays loaded.");
            return null;
        }
        finally
        {
            if (cancellable)
            {
                Volatile.Write(ref _loadSource, null);
            }
        }
    }

    /// <summary>
    /// Closes the current MCP connections and connects the configured servers
    /// again. Tool names already taken by built-in, plugin, and external tools
    /// are not reused. Callers rebuild the executors afterwards.
    /// </summary>
    private async Task ReloadMcpAsync(CancellationToken cancellationToken)
    {
        var previous = _mcp;
        _mcp = McpCatalog.Empty;
        await previous.DisposeAsync();
        if (!_settings.Mcp)
        {
            return;
        }

        var notes = new List<string>();
        var definitions = McpServerDiscovery.WithSession(
            new McpServerDiscovery(_home).Collect(_workspace.Root, notes),
            _frontEnd.McpServers);
        foreach (var note in notes)
        {
            Note(note);
        }

        if (definitions.Count == 0)
        {
            return;
        }

        SetActivity(SessionActivity.LoadingTools);
        foreach (var definition in definitions)
        {
            Publish(new LoadingProgressed(LoadingKind.McpServer, definition.Name));
        }

        try
        {
            var reserved = new HashSet<string>(_loadedPlugins.ToolNames, StringComparer.Ordinal)
            {
                McpResourceTools.ListToolName,
                McpResourceTools.ReadToolName
            };
            foreach (var tool in _external.PlanTools.Concat(_external.WorkTools))
            {
                reserved.Add(tool.Definition.Name);
            }

            _mcp = await McpCatalog.ConnectAsync(
                definitions,
                _workspace.Root,
                _settings.McpToolApproval,
                reserved,
                cancellationToken,
                new McpHostCallbacks(() => _workspace.Root, _mcpQuestions, NoteMcpToolsChanged));
        }
        finally
        {
            SetActivity(SessionActivity.Idle);
        }

        foreach (var note in _mcp.Notes)
        {
            Note(note);
        }
    }

    private void ApplyPlugins(PluginCatalog loaded)
    {
        _syntaxService?.Retire();
        _syntaxService = new SyntaxService(loaded.Tokenizers, _syntaxLimiter, Note);
        _formatter.UsePlugins(new PluginFormatterSet(loaded.Formatters));
        _notifier.UsePlugins(new PluginNotifierSet(loaded.Notifiers));
        _syntaxReady = false;
        _statusBoard.Retire();
        _loadedPlugins = loaded;
        _chromeEstimator = default;
        var registeredSearchNames = _builtInSearchBackends.Concat(_plugins.SearchBackends)
            .Select(static backend => backend.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var backend in loaded.SearchBackends.Where(backend => registeredSearchNames.Contains(backend.Name)))
        {
            Note($"The search provider '{backend.Name}' from a plugin is ignored: a provider with that name is already registered.");
        }

        Volatile.Write(ref _hooks, new PluginHookPipeline(loaded.Hooks, Note, loaded.RawHooks, loaded.RawHookOwners));
        _placeholders = new PluginPlaceholderTable(_loadedPlugins.Placeholders, Note);
        _placeholders.SetModels(_modelView);
        _statusBoard = new PluginStatusBoard(PublishStatusFields, Note);
        _statusAttached = false;
    }

    private void PublishStatusFields(IReadOnlyList<StatusFieldValue> fields)
    {
        Publish(new StatusFieldsChanged(fields));
    }

    /// <summary>
    /// Loads operator plugins off the calling thread and reports each one as
    /// it starts. Returns false when a <paramref name="cancellable"/> reload
    /// was interrupted; the previous plugins then stay loaded.
    /// </summary>
    private async Task<bool> ReloadPluginsAsync(
        CancellationToken cancellationToken,
        bool cancellable = false)
    {
        if (!_settings.Plugins)
        {
            ApplyPlugins(PluginCatalog.Empty);
            return true;
        }

        SetActivity(SessionActivity.LoadingPlugins);
        try
        {
            var loaded = await LoadOffThreadAsync(
                token => PluginCatalog.Load(
                    _home,
                    _workspace,
                    enabled: true,
                    _toolHost,
                    name => Publish(new LoadingProgressed(LoadingKind.Plugin, name)),
                    token,
                    showRawHookNotices: _settings.ShowRawHookNotices),
                cancellable,
                cancellationToken);
            if (loaded is null)
            {
                return false;
            }

            ApplyPlugins(loaded);
            return true;
        }
        finally
        {
            SetActivity(SessionActivity.Idle);
        }
    }

    private void WritePluginNotes()
    {
        foreach (var note in _loadedPlugins.Notes)
        {
            Note(note);
        }
    }

    /// <summary>
    /// Ends the plugin session while the current snapshot is still current,
    /// applies <paramref name="change"/>, then starts it again when it was open.
    /// </summary>
    private Task RebindPluginSessionAsync(Action change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        return RebindPluginSessionAsync(
            () =>
            {
                change();
                return Task.CompletedTask;
            },
            cancellationToken);
    }

    private async Task RebindPluginSessionAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var reopen = _pluginSessionOpen || _syntaxReady;
        if (reopen)
        {
            await ClosePluginSessionAsync(cancellationToken);
        }

        try
        {
            await change();
        }
        catch (Exception)
        {
            if (reopen)
            {
                await OpenPluginSessionAsync(cancellationToken);
            }

            throw;
        }

        if (reopen)
        {
            await OpenPluginSessionAsync(cancellationToken);
        }
    }

    private async Task OpenPluginSessionAsync(CancellationToken cancellationToken)
    {
        if (!_pluginSessionOpen && _loadedPlugins.Hooks.Count > 0)
        {
            _pluginSessionOpen = true;
            await _hooks.StartAsync(CurrentPluginSession(), cancellationToken);
        }

        if (!_syntaxReady && _syntaxService is not null)
        {
            _syntaxReady = true;
            _frontEnd.SyntaxReady?.Invoke(_syntaxService);
        }
    }

    private async Task ClosePluginSessionAsync(CancellationToken cancellationToken)
    {
        if (!_pluginSessionOpen)
        {
            return;
        }

        _pluginSessionOpen = false;
        await _hooks.EndAsync(CurrentPluginSession(), cancellationToken);
    }

    private PluginSession CurrentPluginSession() =>
        new(_workspace.Root, _sessionId, _approval.Value);

    private async Task ChangePluginsAsync(string argument, CancellationToken cancellationToken)
    {
        var parts = argument.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            foreach (var line in _loadedPlugins.Describe(_settings.Plugins))
            {
                Note(line);
            }

            var hidden = PluginInventory.List(_home, _workspace.Root)
                .Where(entry => !_loadedPlugins.Plugins.Any(plugin =>
                    plugin.Source == entry.Source
                    && ExternalToolNames.OverlayComparer.Equals(
                        plugin.DirectoryName,
                        entry.DirectoryName)))
                .ToArray();
            if (hidden.Length > 0)
            {
                foreach (var line in PluginInventory.Format(hidden))
                {
                    Note(line);
                }
            }

            if (!_settings.Plugins)
            {
                Note(PluginInventory.DiscoveryOff);
            }

            return;
        }

        if (CatalogCommand.LooksLike(parts))
        {
            await ChangePluginDirectoryAsync(parts, cancellationToken);
            return;
        }

        var command = parts[0].ToLowerInvariant();
        if (parts.Length != 1 || command is not ("on" or "off" or "reload"))
        {
            Error(
                "Plugins command must be /plugins, /plugins on|off|reload, "
                + "/plugins enable|disable|show <directory>, "
                + "or /plugins home|project enable|disable|show <directory>.");
            return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before reloading plugins.");
            return;
        }

        await ClosePluginSessionAsync(cancellationToken);
        if (command != "reload")
        {
            SaveSettings(current => current.WithPlugins(command == "on"));
        }

        // Only a plain reload may be cancelled, and only while plugins load:
        // tool names reserve against the plugins that end up loaded.
        if (!await ReloadPluginsAsync(cancellationToken, cancellable: command == "reload"))
        {
            await OpenPluginSessionAsync(cancellationToken);
            return;
        }

        await ReloadExternalToolsAsync(CancellationToken.None);
        PublishPluginEnvironment();
        try
        {
            ReplaceClients();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Error(exception.Message);
        }

        RebuildExecutors();
        ReplaceLiveSystem();
        WritePluginNotes();
        WriteExternalNotes();
        RefreshSlashCommands();
        await OpenPluginSessionAsync(cancellationToken);
        Note(command == "reload" ? "Plugins reloaded" : "Plugins  " + Title(command));
    }

    private async Task ChangePluginDirectoryAsync(
        IReadOnlyList<string> parts,
        CancellationToken cancellationToken)
    {
        if (!CatalogCommand.TryParse(parts, out var command, out var error) || command is null)
        {
            Error(error);
            return;
        }

        if (_turnActive && command.Verb != "show")
        {
            Error("Finish the current turn before reloading plugins.");
            return;
        }

        var source = command.Source switch
        {
            "home" => PluginSource.Home,
            "project" => PluginSource.Project,
            _ => (PluginSource?)null
        };
        if (command.Verb == "show")
        {
            if (!PluginInventory.TryFind(_home, _workspace.Root, command.DirectoryName, source, out var entry, out error)
                || entry is null)
            {
                Error(error);
                return;
            }

            foreach (var line in PluginInventory.Format(entry))
            {
                Note(line);
            }

            if (!_settings.Plugins)
            {
                Note(PluginInventory.DiscoveryOff);
            }

            return;
        }

        var enabled = command.Verb == "enable";
        if (!PluginInventory.TrySetEnabled(
                _home,
                _workspace.Root,
                command.DirectoryName,
                source,
                enabled,
                out var updated,
                out var changed,
                out error)
            || updated is null)
        {
            Error(error);
            return;
        }

        if (changed)
        {
            await ClosePluginSessionAsync(cancellationToken);
            await ReloadPluginsAsync(CancellationToken.None);
            await ReloadExternalToolsAsync(CancellationToken.None);
            PublishPluginEnvironment();
            try
            {
                ReplaceClients();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Error(exception.Message);
            }

            RebuildExecutors();
            ReplaceLiveSystem();
            WritePluginNotes();
            WriteExternalNotes();
            RefreshSlashCommands();
            await OpenPluginSessionAsync(cancellationToken);
        }

        Note(changed
            ? $"Plugin {updated.DirectoryName}  {(enabled ? "Enabled" : "Disabled")}"
            : $"Plugin {updated.DirectoryName} is already {(enabled ? "enabled" : "disabled")}.");
        if (enabled && !_settings.Plugins)
        {
            Note(PluginInventory.DiscoveryOff);
        }
    }

    private IReadOnlyList<SlashCompletion> PluginHelp() =>
        [.. PluginCommands().Select(static command => new SlashCompletion(
            command.Name,
            command.Help,
            [command.Name],
            [.. command.Arguments.Select(static argument => new SlashCompletion(
                argument.Name,
                argument.Help,
                argument.Keys,
                [.. argument.Arguments.Select(PluginArgumentCompletion)],
                argument.ArgumentsOptional,
                [.. argument.ArgumentsAfterValue.Select(PluginArgumentCompletion)]))]))];

    private static SlashCompletion PluginArgumentCompletion(PluginCommandArgument argument) =>
        new(
            argument.Name,
            argument.Help,
            argument.Keys,
            [.. argument.Arguments.Select(PluginArgumentCompletion)],
            argument.ArgumentsOptional,
            [.. argument.ArgumentsAfterValue.Select(PluginArgumentCompletion)]);

    private IReadOnlyList<ISlashCommand> PluginCommands()
    {
        var commands = new List<ISlashCommand>(_plugins.Commands);
        commands.AddRange(_loadedPlugins.Commands);
        return commands;
    }

    private void PublishPluginEnvironment()
    {
        var environment = PluginEnvironmentFactory.Create(
            _home,
            _workspace.Root,
            _loadedPlugins,
            _external,
            _skills);
        _placeholders.SetEnvironment(environment);
        _placeholders.SetModels(_modelView);
        _loadedPlugins.Attach(environment, Note);
        _loadedPlugins.AttachSession(_modelView, Note);
        _loadedPlugins.AttachClients(_clientView, Note);
        _loadedPlugins.AttachDataDirectories(_home, _workspace.Root, Note);
        if (!_statusAttached)
        {
            _statusAttached = true;
            _loadedPlugins.AttachStatus(_statusBoard, Note);
        }
    }

    private void WriteExternalNotes()
    {
        foreach (var note in _external.Notes)
        {
            Note(note);
        }
    }

    private void BindReviewConversation()
    {
        _reviewContext.Conversation = _transcript;
    }

    private IStreamingChatClient ReviewerClient()
    {
        if (!_settings.ApprovalModel.Enabled)
        {
            _models.SetApproval(null, null);
            _clientView.ReleaseReview();
            return _models.Work;
        }

        EnsureApprovalClient();
        return _models.Approval!;
    }

    private ReasoningOptions? ReviewerReasoning()
    {
        if (!_settings.ApprovalModel.Enabled)
        {
            return CurrentReasoning();
        }

        var model = _settings.Catalog.GetModel(
            new ProviderName(_settings.ApprovalModel.Provider!),
            _settings.ApprovalModel.Model!);
        return SideThinking(_settings.ApprovalModel.ThinkingEffort, model).ToReasoningOptions(model);
    }

    private void EnsureApprovalClient()
    {
        var key = ApprovalClientKey(_settings.ApprovalModel);
        if (_models.HasApproval(key))
        {
            return;
        }

        if (!TryPrepareReviewerClient(_settings.ApprovalModel, extended: false, out var client, out var error)
            || client is null)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? "The approval model could not be created."
                    : error);
        }

        _models.SetApproval(client, key);
        _clientView.ReleaseReview();
    }

    private string ApprovalClientKey(ApprovalModelSettings settings)
    {
        var selected = _settings.ForReviewer(settings);
        return settings.Provider
            + "\n" + settings.Model
            + "\n" + selected.ServiceTier
            + "\n" + selected.Speed
            + "\n" + selected.ContextWindow
            + "\n" + selected.MaxOutputTokens;
    }

    private void ReleaseFittedApprovalClient()
    {
        if (_settings.ExtendedApproval.Enabled
            && _models.Extended is not null
            && !_models.HasExtended(ApprovalClientKey(_settings.ExtendedApproval.Reviewer)))
        {
            _models.SetExtended(null, null);
        }

        if (!_settings.ApprovalModel.Enabled)
        {
            return;
        }

        var key = ApprovalClientKey(_settings.ApprovalModel);
        if (_models.HasApproval(key))
        {
            return;
        }

        _models.SetApproval(null, null);
        _clientView.ReleaseReview();
    }

    /// <summary>
    /// The extended reviewer, or null when extended approval is off. Its client
    /// is cached apart from the work and primary review clients and uses its
    /// own provider credentials. An enabled switch that cannot build a client fails.
    /// </summary>
    private ExtendedApprovalReviewer? CreateExtendedReviewer()
    {
        var extended = _settings.ExtendedApproval;
        if (!extended.Enabled)
        {
            _models.SetExtended(null, null);
            return null;
        }

        var reviewer = extended.Reviewer;
        var key = ApprovalClientKey(reviewer);
        if (!_models.HasExtended(key))
        {
            if (!TryPrepareReviewerClient(reviewer, extended: true, out var client, out var error) || client is null)
            {
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(error)
                        ? "The extended approval model could not be created."
                        : error);
            }

            _models.SetExtended(client, key);
        }

        var model = _settings.Catalog.GetModel(new ProviderName(reviewer.Provider!), reviewer.Model!);
        var context = CurrentPromptContext().WithMode("review");
        var system = ApplyPluginPrompt(_prompts.ComposeReviewExtended(context, _placeholders), "review");
        return new ExtendedApprovalReviewer(
            new ModelApprovalReviewer(
                WithModelHooks(_models.Extended!, PluginModelPurpose.ExtendedReview),
                system,
                SideThinking(reviewer.ThinkingEffort, model).ToReasoningOptions(model),
                request => ExtendedApprovalPrompt.UserText(
                    request,
                    CurrentPromptBinding(CurrentPromptContext().WithMode("review")),
                    _prompts.ReviewExtendedUser,
                    _prompts.AttachmentsFor(PromptNames.ReviewExtendedUser)),
                _settings.ApprovalRetry.ToOptions(),
                "The extended approval reviewer"),
            extended.Trigger,
            extended.IncludePrimaryReview);
    }

    /// <summary>
    /// Projects old successful tool results out of the supplied transcript.
    /// Main-turn callers invalidate their usage anchor when applying a rewrite,
    /// because the previous provider report still counts the removed text.
    /// </summary>
    private IReadOnlyList<ChatItem> Microcompact(IReadOnlyList<ChatItem> transcript)
    {
        var settings = _settings.MicroCompaction;
        return settings.Enabled
            ? ToolResultPruner.Prune(
                transcript,
                ContextCompactor.OmittedResultText,
                settings.ProtectTokens,
                settings.MinimumTokens,
                settings.ProtectTurns)
            : transcript;
    }

    internal Task TopicTask => _topicNaming.Completion;

    private void StartTopic(bool announce)
    {
        var conversation = CompactionText.Conversation(TranscriptExport.ConversationItems(_archive.Snapshot()));
        if (conversation.Length == 0)
        {
            if (announce)
            {
                Error("There is no conversation to name yet.");
            }

            return;
        }

        HarnessSettings selected;
        try
        {
            selected = _settings.ForTopic();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Error("Topic naming failed: " + exception.Message);
            return;
        }

        var system = _prompts.ComposeNamed(PromptNames.Topic, _prompts.Topic,
            CurrentPromptBinding(CurrentPromptContext().WithMode("topic")));
        var request = new ChatRequest(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, TopicNamingPrompt.UserText(conversation))],
            [],
            SideThinking(_settings.TopicModel.ThinkingEffort, selected.ActiveModel).ToReasoningOptions(selected.ActiveModel));
        // Naming events belong to the session and cannot fail the initiating input.
        var capture = _inputCapture.Value;
        _inputCapture.Value = null;
        try
        {
            using (BeginOrigin(null))
            {
                _topicNaming.Start(() => OpenTopicClient(selected), request, announce);
            }
        }
        finally
        {
            _inputCapture.Value = capture;
        }
    }

    private void OnTopicActivityChanged(object? sender, EventArgs args) =>
        SetTopicActivity(_topicNaming.Running);

    private void OnTopicCompleted(object? sender, TopicNamingResult result) =>
        ReportTopicResult(result.Topic, result.Error);

    /// <summary>
    /// Shows <c>Naming Topic</c> while the request runs. A turn has its own
    /// caption, so naming only owns the row while no turn or compaction does.
    /// </summary>
    private void SetTopicActivity(bool naming)
    {
        if (_turnActive || _compacting)
        {
            return;
        }

        SetActivity(naming ? SessionActivity.NamingTopic : SessionActivity.Idle);
    }

    private void ReportTopicResult(string? topic, string? error)
    {
        if (error is not null)
        {
            Note(error);
            return;
        }

        if (topic is null)
        {
            return;
        }

        if (HasConversation())
        {
            try
            {
                SaveSession();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The topic is set for this process; the next save writes it.
                Note("Topic  " + topic + "  ·  not saved: " + exception.Message);
                RefreshChrome();
                return;
            }
        }

        RefreshChrome();
        Note("Topic  " + topic);
    }

    private void SaveTopicChange()
    {
        if (HasConversation())
        {
            SaveSession();
        }

        RefreshChrome();
    }

    private bool TryPrepareCompactionClient(
        CompactionModelSettings settings,
        out IStreamingChatClient? client,
        out string error)
    {
        client = null;
        error = string.Empty;
        if (!settings.Enabled)
        {
            return true;
        }

        try
        {
            client = CreateCompactionClient(settings);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or KeyNotFoundException
            or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
    }

    private IStreamingChatClient CreateCompactionClient(CompactionModelSettings settings)
    {
        var selected = _settings.ForCompaction(settings);
        // The caller may still be on the previous compaction model. The cap
        // follows the model this client will serve. The key is stored only
        // after that choice is committed.
        var host = _settings.WithCompactionModel(settings);
        return CreateClient(selected.WithOutputTokenCap(LimitsFor(host).SummaryOutputCap()), PluginHttpPurpose.Compaction);
    }

    private IStreamingChatClient CreateSummaryClient(HarnessSettings selected) =>
        CreateClient(selected.WithOutputTokenCap(LimitsFor(selected).SummaryOutputCap()), PluginHttpPurpose.Compaction);

    private void ReplaceCompactionClient(CompactionModelSettings settings, IStreamingChatClient? client)
    {
        if (client is null)
        {
            _models.SetCompaction(null, null);
            _compactor = CreateCompactor();
            return;
        }

        _models.SetCompaction(client, CompactionClientKey(settings));
        _compactor = CreateCompactor(CompactionReasoning());
    }

    [MemberNotNull(nameof(_compactor))]
    private void BindCompactor()
    {
        if (!_settings.CompactionModel.Enabled)
        {
            _models.SetCompaction(null, null);
            _compactor = CreateCompactor();
            return;
        }

        if (!TryPrepareCompactionClient(_settings.CompactionModel, out var client, out var error)
            || client is null)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? "The compaction model could not be created."
                    : error);
        }

        _models.SetCompaction(client, CompactionClientKey(_settings.CompactionModel));
        _compactor = CreateCompactor(CompactionReasoning());
    }

    private void EnsureCompactionClient()
    {
        if (!_settings.CompactionModel.Enabled)
        {
            EnsureSessionSummaryClient();
            return;
        }

        var key = CompactionClientKey(_settings.CompactionModel);
        if (_models.HasCompaction(key))
        {
            return;
        }

        if (!TryPrepareCompactionClient(_settings.CompactionModel, out var client, out var error)
            || client is null)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? "The compaction model could not be created."
                    : error);
        }

        ReplaceCompactionClient(_settings.CompactionModel, client);
    }

    private void EnsureSessionSummaryClient()
    {
        var key = SessionSummaryClientKey();
        if (_models.HasCompaction(key))
        {
            return;
        }

        var client = CreateSummaryClient(_settings);
        _models.SetCompaction(client, key);
        _compactor = CreateCompactor();
    }

    private string SessionSummaryClientKey() =>
        "session\n"
        + _settings.Provider.Value
        + "\n" + _settings.Model
        + "\n" + _settings.ServiceTier
        + "\n" + _settings.Speed
        + "\n" + CurrentLimits().SummaryOutputCap();

    private IChatClient ResolveSummaryClient()
    {
        EnsureCompactionClient();
        return _models.Compaction
            ?? throw new InvalidOperationException("The summary client could not be created.");
    }

    private IStreamingChatClient OpenSideCompactionClient(
        IStreamingChatClient answerClient,
        out bool owned)
    {
        var client = _settings.CompactionModel.Enabled
            ? CreateCompactionClient(_settings.CompactionModel)
            : CreateSummaryClient(_settings);
        owned = !ReferenceEquals(client, _models.Work)
            && !ReferenceEquals(client, _models.Compaction)
            && !ReferenceEquals(client, answerClient);
        return client;
    }

    private ThinkingSelection SideThinking(ThinkingSelection selection, ModelSettings model) =>
        ThinkingSelection.ResolveForSideModel(selection, _thinkingEffort, model);

    private ReasoningOptions? CompactionReasoning()
    {
        if (!_settings.CompactionModel.Enabled
            || _settings.CompactionModel.Provider is null
            || _settings.CompactionModel.Model is null)
        {
            return null;
        }

        var model = _settings.Catalog.GetModel(
            new ProviderName(_settings.CompactionModel.Provider),
            _settings.CompactionModel.Model);
        return SideThinking(_settings.CompactionModel.ThinkingEffort, model).ToReasoningOptions(model);
    }

    private (int? Window, int? MaxTokens, bool UseMaxTokens) SummaryWriter(HarnessSettings settings)
    {
        var compaction = settings.CompactionModel;
        if (!compaction.Enabled || compaction.Provider is null || compaction.Model is null)
        {
            return (null, null, false);
        }

        try
        {
            // The compaction model's own budget, not the session's /context choice.
            var selected = settings.ForCompaction(compaction);
            return (Math.Min(selected.ContextWindow, settings.ContextWindow), selected.ActiveModel.MaxTokens, true);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return (null, null, false);
        }
    }

    private string CompactionClientKey(CompactionModelSettings settings)
    {
        var selected = _settings.ForCompaction(settings);
        return settings.Provider
            + "\n" + settings.Model
            + "\n" + selected.ServiceTier
            + "\n" + selected.Speed
            + "\n" + selected.ContextWindow
            + "\n" + CurrentLimits().SummaryOutputCap();
    }

    private ReasoningOptions? CurrentReasoning() =>
        _thinkingEffort.ToReasoningOptions(_settings.ActiveModel);

    private string CurrentThinkingStatus() =>
        ThinkingStatus.For(_settings.ActiveModel, _thinkingEffort);

    private string CurrentPromptStatus() =>
        string.Equals(
            _promptResolution.PromptSet,
            PromptSetNames.Default,
            StringComparison.Ordinal)
                ? string.Empty
                : _promptResolution.PromptSet;

    private void WritePromptNotes()
    {
        foreach (var note in _promptResolution.Notes)
        {
            Note(note);
        }
    }

    private void RefreshSlashCommands()
    {
        var menu = SlashMenu.Create(
            PluginCommands(),
            ThinkingCompletions.For(_settings.ActiveModel),
            ModelCompletions.For(_settings.Catalog, _settings.Provider),
            PromptSetCompletions.For(_promptResolution),
            PromptAttachmentCompletions.For(_promptResolution),
            ToolCompletions.All,
            ExportCompletions.All,
            ReviewerCompletions.Model(_settings, _settings.ApprovalModel, extended: false),
            ReviewerCompletions.Thinking(_settings, _settings.ApprovalModel),
            ContextWindowSelection.Completions(_settings.ActiveModel),
            SideModelCompletions.CompactionModel(_settings),
            SideModelCompletions.CompactionThinking(_settings),
            CatalogSlotCompletions.For(_settings.ActiveModel.ServiceTiers),
            CatalogSlotCompletions.For(_settings.ActiveModel.Speeds),
            ReviewerCompletions.Slot(_settings, _settings.ApprovalModel, serviceTier: true),
            ReviewerCompletions.Slot(_settings, _settings.ApprovalModel, serviceTier: false),
            ReviewerCompletions.Extended(_settings),
            SideModelCompletions.CompactionSlot(_settings, serviceTier: true),
            SideModelCompletions.CompactionSlot(_settings, serviceTier: false),
            ReviewerCompletions.Context(_settings, _settings.ApprovalModel),
            SideModelCompletions.CompactionContext(_settings),
            SideModelCompletions.Resource(_settings),
            SideModelCompletions.Topic(_settings));
        menu = menu.Select(command => command.Name switch
        {
            "pursue" => command with { Arguments = SideModelCompletions.Pursue(_settings, command.ArgumentOptions) },
            "agents" => command with { Arguments = AgentCompletions() },
            "mode" => command with { Arguments = ModeCompletions() },
            "theme" => command with { Arguments = ThemeCompletions() },
            "web" => command with { Arguments = WebCompletions.For(WebBackendNames()) },
            "login" => command with { Arguments = AccountCompletions.ForLogin(_settings.Catalog, _credentials) },
            "logout" => command with { Arguments = AccountCompletions.ForLogout(_settings.Catalog, _credentials) },
            _ => command
        }).ToArray();
        menu = [.. menu, .. _mcp.Prompts.Select(PromptCompletion)];
        Publish(new SlashCommandsChanged(menu));
        PublishOptions();
    }

    private static SlashCompletion PromptCompletion(McpPromptEntry entry)
    {
        var help = string.IsNullOrWhiteSpace(entry.Description)
            ? $"MCP prompt from {entry.ServerName}"
            : entry.Description.ReplaceLineEndings(" ").Trim();
        return new SlashCompletion(entry.Command, help, [entry.Command]);
    }

    private int PlanToolCount => _models.Multimodal is null
        ? _planExecutor.Definitions.Count
        : _planMultimodalExecutor.Definitions.Count;

    private int WorkToolCount => _models.Multimodal is null
        ? _workExecutor.Definitions.Count
        : _workMultimodalExecutor.Definitions.Count;

    private SessionChrome CurrentChrome()
    {
        if (!ReferenceEquals(_chromeEstimator.Settings, _settings))
        {
            _chromeEstimator = (_settings, GetEstimator().Resolved);
        }

        var estimatorFallback = _chromeEstimator.Resolved == EstimatorSelection.Classic
            && _startupEstimator.ResolveDefault() != EstimatorSelection.Classic;
        return new(
            _settings.Model,
            _workspace.Root,
            _planMode,
            _approval,
            CurrentThinkingStatus(),
            CurrentPromptStatus(),
            _settings.ContextWindow,
            CatalogSlotStatus.For("Tier", _settings.ServiceTier),
            CatalogSlotStatus.For("Speed", _settings.Speed),
            _settings.Agents.Enabled,
            _customMode,
            _settings.Provider.Value,
            _sessionId,
            CurrentPending(),
            ReviewerStatus.Chrome(_settings, _settings.ApprovalModel),
            _settings.ExtendedApproval.Enabled
                ? new ExtendedApprovalChrome(
                    ReviewerStatus.Chrome(_settings, _settings.ExtendedApproval.Reviewer)!,
                    DisplayCase.Token(_settings.ExtendedApproval.Trigger.Value),
                    _settings.ExtendedApproval.IncludePrimaryReview)
                : null,
            SideModelStatus.CompactionChrome(_settings, _settings.CompactionModel),
            SideModelStatus.ResourceChrome(_settings, _settings.ResourceModels.Image),
            SideModelStatus.ResourceChrome(_settings, _settings.ResourceModels.Audio),
            SideModelStatus.ResourceChrome(_settings, _settings.ResourceModels.Video),
            _topicNaming.Snapshot().Text ?? string.Empty,
            SideModelStatus.ResourceChrome(_settings, _settings.ResourceModels.Document))
        {
            StartedUtc = _sessionCreatedUtc,
            Metrics = _events.Metrics,
            TokenEstimator = _chromeEstimator.Resolved?.ToString(),
            TokenEstimatorFallback = estimatorFallback,
            TokenEstimatorFallbackFrom = estimatorFallback ? _startupEstimator.ToString() : null,
            TokenEstimatorNextLaunch = _startupEstimator != _persisted.TokenEstimator ? _persisted.TokenEstimator.ToString() : null,
            CompactionLimit = ContextAccountant.CompactLimit(_settings.ContextWindow, _settings.CompactionThreshold,
                _settings.ActiveModel.MaxTokens, _settings.ReservedOutputTokens),
            ReportedReasoningTokens = _usage.ReasoningTokens,
            UserTurns = _ledger.UserTurns,
            ModelCalls = _ledger.ModelCalls,
            ToolCalls = _ledger.ToolCalls,
            SkillsEnabled = _settings.Skills,
            ExternalToolsEnabled = _settings.ExternalTools,
            PlanTools = PlanToolCount,
            WorkTools = WorkToolCount,
            ExternalTools = _external.Tools.Count,
            PluginsEnabled = _settings.Plugins,
            Plugins = _loadedPlugins.Plugins.Count,
            GlobalRulesEnabled = _settings.RuleFiles.Global,
            ProjectRulesEnabled = _settings.RuleFiles.Project,
            McpEnabled = _settings.Mcp,
            McpServers = _mcp.Servers.Count(server => server.Status == McpConnectionStatus.Connected),
            McpTools = _mcp.Tools.Count
        };
    }

    private void PublishChangedChrome()
    {
        // A session switch publishes its identity only after the new document is ready for replay.
        if (_publishedChrome is null || _publishedChrome.SessionId != _sessionId)
        {
            return;
        }

        var current = CurrentChrome();
        if (_publishedChrome != current)
        {
            _publishedChrome = current;
            Publish(new ChromeChanged(current));
        }
    }

    private void RefreshChrome()
    {
        _publishedChrome = CurrentChrome();
        Publish(new ChromeChanged(_publishedChrome));
        PublishOptions();
    }

    /// <summary>
    /// Publishes the option catalog when it changed. Chrome, preference, and
    /// slash-menu refreshes all call this, so a front end never misses a
    /// change to a value or its choices.
    /// </summary>
    private void PublishOptions()
    {
        var options = ListOptions();
        if (_publishedOptions is not null && _publishedOptions.SequenceEqual(options, SessionOptionComparer.Instance))
        {
            return;
        }

        _publishedOptions = options;
        Publish(new SessionOptionsChanged(options));
    }

    private SessionPreferences CurrentPreferences() =>
        new(
            _settings.EstimatedTokens,
            _settings.TodoBar,
            _settings.TodoBarRows,
            _settings.VerboseTools,
            _settings.VerboseCommands,
            _settings.VerboseResults,
            _settings.VerboseCalls,
            _settings.VerboseApprovals,
            _settings.VerboseReview,
            _settings.VerboseThinking,
            _settings.StatusLine.Enabled,
            _settings.StatusLine.Fields,
            _settings.StatusLine.Rules,
            _settings.StatusLine.DropOrder,
            _settings.StatusLine.TitleCase,
            _settings.Theme,
            _settings.ApprovalColors);

    private void PublishPreferences()
    {
        Publish(new PreferencesChanged(CurrentPreferences()));
        PublishChangedChrome();
        PublishOptions();
    }

    private void PromoteAfterTools()
    {
        ShowTodos();
        if (_queue.InterruptAfterTools)
        {
            _turnSource?.Cancel();
        }
    }

    private void ShowTodos()
    {
        Publish(new TodosChanged(_todos.Snapshot()));
    }

    private void ShowTodoList()
    {
        Publish(new TodosListed(_todos.Snapshot()));
    }

    private void ShowQueue()
    {
        var content = _deferredStops.Select(SessionContent.Literal).Concat(_queue.Contents()).ToImmutableArray();
        Publish(new QueueChanged(content));
    }

    // Follow-up text only. Leave _deferredStops so a later /clear, /resume,
    // or /fork still runs in the order it was typed.
    private void DiscardQueue()
    {
        _queue.Clear();
        _media.DiscardQueued();
        ShowQueue();
    }

    /// <summary>
    /// The side question currently in flight, if one has been started.
    /// </summary>
    internal Task SideQuestionTask => _sideQuestions.Completion;

    /// <summary>
    /// Cancels the side question without interrupting the main turn.
    /// </summary>
    public bool TryCancelSideQuestion() => _sideQuestions.TryCancel();

    /// <summary>
    /// Drops the in-memory side questions for this process.
    /// </summary>
    public void ClearSideQuestions()
    {
        _sideQuestions.Clear(announce: true);
    }

    /// <summary>
    /// Adds a follow-up that is sent when the current tool batch or turn ends.
    /// The pump cannot re-enter <see cref="SubmitAsync"/>, so a slash command
    /// is handled here. Commands that only report state run immediately.
    /// <c>/clear</c>, <c>/resume</c>, and <c>/fork</c> cancel the busy turn,
    /// stay visible in the queue, and run in order when that work unwinds.
    /// During compaction they are refused. <c>/quit</c> still cancels that
    /// work and leaves.
    /// Blank text does not enqueue; when a follow-up is already waiting it
    /// interrupts so that text is delivered now.
    /// </summary>
    public void Enqueue(string input) => AcceptQueuedInput(input, remember: true);

    /// <summary>
    /// Accepts pump input, awaiting child inspection without starting another turn.
    /// </summary>
    public async Task EnqueueAsync(string input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        var trimmed = input.Trim();
        if (TryRunOverridingCommand(trimmed))
        {
            return;
        }

        if (SessionCommand.TryParse(trimmed, out var quick)
            && quick.Verb == SessionVerb.Quick)
        {
            await HandleQuickAsync(quick.Argument, queueOnly: true, cancellationToken);
            return;
        }

        if (SessionCommand.TryParse(trimmed, out var command) && command.Verb == SessionVerb.Child)
        {
            _recall.Close();
            await HandleCommandAsync(command, cancellationToken);
            return;
        }
        Enqueue(input);
    }

    private void AcceptQueuedInput(string input, bool remember)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input))
        {
            ReleaseQueuedFollowUp();
            return;
        }

        var trimmed = input.Trim();
        if (remember)
        {
            RememberPrompt(trimmed);
        }

        if (SessionCommand.TryParse(trimmed, out var command))
        {
            if (command.Verb == SessionVerb.Quit)
            {
                ClearDeferredStops();
                _quitRequested = true;
                TryInterrupt();
                return;
            }

            if (command.Verb == SessionVerb.Pursue)
            {
                RunPursueWhileBusy(command, trimmed);
                return;
            }

            if (RunsWhileBusy(command))
            {
                if (!TryRunWhileBusy(command))
                {
                    RefuseCommand(trimmed);
                }

                return;
            }

            if (AppliesNextTurn(command))
            {
                _recall.Close();
                RunNextTurnSetting(command);
                return;
            }

            if (!_compacting && StopsBusyTurn(command.Verb))
            {
                _deferredStops.Add(trimmed);
                ShowQueue();
                TryInterrupt();
                return;
            }

            RefuseCommand(trimmed);
            return;
        }

        var content = SessionContent.Legacy(trimmed);
        if (PrepareSubmittedDraft(content, forQueue: true))
        {
            QueueFollowUp(_media.AttachPendingImages(content, CurrentOrigin));
        }
    }

    private bool PrepareSubmittedDraft(SessionContent content, bool forQueue = false, bool requireOwnedImages = false)
    {
        var queued = _queue.Contents();
        var error = _media.SubmissionError(content, CurrentOrigin, CurrentResourceLimits, queued, forQueue, requireOwnedImages);
        if (error.Length > 0)
        {
            Error(error);
            return false;
        }

        _media.PruneDrafts(content, CurrentOrigin, queued, _archive, _transcript, retainDraftImages: false);
        return true;
    }

    private void QueueFollowUp(SessionContent content, bool quickPrompt = false)
    {
        _media.MarkQueued(content, CurrentOrigin);
        _queue.Enqueue(content, CurrentOrigin, interruptAfterTools: !quickPrompt);
        _inputCapture.Value?.MarkQueued();
        ShowQueue();
    }

    private void ReleaseQueuedFollowUp()
    {
        if (_queue.Count > 0 || _deferredStops.Count > 0)
        {
            TryInterrupt();
        }
    }

    private bool ConsumeQuit()
    {
        if (!_quitRequested)
        {
            return false;
        }

        _quitRequested = false;
        return true;
    }

    private bool RefuseBusyCommand(string input)
    {
        if (!SettingsBusy || !SessionCommand.TryParse(input, out var command))
        {
            return false;
        }

        if (command.Verb == SessionVerb.Quit || RunsWhileBusy(command) || AppliesNextTurn(command))
        {
            return false;
        }

        if (!_compacting && (OverriddenByPlugin(input) || command.Verb == SessionVerb.Unknown || StopsBusyTurn(input)))
        {
            return false;
        }

        if (!_compacting && command.Verb is SessionVerb.Cd or SessionVerb.Space)
        {
            return WorkspaceChangeBlocked();
        }

        if (command.Verb == SessionVerb.Pursue
            && PursueArguments.TryParse(command.Argument, out var pursue, out _)
            && pursue.Action == PursueArguments.Action.Show)
        {
            return false;
        }

        RefuseCommand(input);
        return true;
    }

    /// <summary>
    /// Commands whose setting is recorded during a turn or compaction and
    /// applied on the next turn.
    /// </summary>
    internal static bool AppliesNextTurn(SessionCommand command) =>
        command.Verb switch
        {
            SessionVerb.Plan or SessionVerb.Mode or SessionVerb.Thinking or SessionVerb.Tier
                or SessionVerb.Speed or SessionVerb.Context or SessionVerb.Model => true,
            SessionVerb.Web => !WebToolArguments.IsReport(command.Argument),
            SessionVerb.Approval => ExtendedApprovalArguments.IsExtendedCommand(command.Argument)
                ? ExtendedApprovalArguments.AppliesNextTurn(command.Argument)
                : !ApprovalModelArguments.IsModelCommand(command.Argument)
                    && !ApprovalSlotArguments.TryParse(command.Argument, out _),
            _ => false
        };

    private void RunNextTurnSetting(SessionCommand command)
    {
        switch (command.Verb)
        {
            case SessionVerb.Plan:
                var busy = SettingsBusy;
                TogglePlan();
                if (!busy)
                {
                    Note(ModeLabel.For(_planMode));
                }

                break;
            case SessionVerb.Mode:
                ChangeMode(command.Argument);
                break;
            case SessionVerb.Approval:
                ChangeApproval(command.Argument);
                break;
            case SessionVerb.Thinking:
                ChangeThinking(command.Argument);
                break;
            case SessionVerb.Tier:
                ChangeCatalogSlot(command.Argument, serviceTier: true);
                break;
            case SessionVerb.Speed:
                ChangeCatalogSlot(command.Argument, serviceTier: false);
                break;
            case SessionVerb.Context:
                ChangeContext(command.Argument);
                break;
            case SessionVerb.Model:
                QueueModelChange(command.Argument);
                break;
            case SessionVerb.Web:
                ChangeWeb(command.Argument);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.Verb, "The command does not apply next turn.");
        }
    }

    private bool QuitDuringCompaction(string input) =>
        _compacting
        && SessionCommand.TryParse(input, out var command)
        && command.Verb == SessionVerb.Quit;

    private void RefuseCommand(string input)
    {
        Error("Finish the current turn before using " + CommandToken(input) + ".");
    }

    private static string CommandToken(string input)
    {
        var trimmed = input.Trim();
        var space = trimmed.IndexOf(' ');
        return space < 0 ? trimmed : trimmed[..space];
    }

    internal static bool RunsWhileBusy(SessionVerb verb) =>
        verb is SessionVerb.Help
            or SessionVerb.Status
            or SessionVerb.Stats
            or SessionVerb.Todos
            or SessionVerb.Sessions
            or SessionVerb.Agents
            or SessionVerb.Child
            or SessionVerb.Retry
            or SessionVerb.Tokens
            or SessionVerb.Verbose
            or SessionVerb.StatusLine
            or SessionVerb.Btw
            or SessionVerb.Attach
            or SessionVerb.Theme;

    private static bool RunsWhileBusy(SessionCommand command) =>
        RunsWhileBusy(command.Verb) || (command.Verb switch
        {
            SessionVerb.Cd or SessionVerb.Trust or SessionVerb.Notify or SessionVerb.Formatters or SessionVerb.Topic
                or SessionVerb.Estimator or SessionVerb.NativeTools or SessionVerb.Tools or SessionVerb.Skills or SessionVerb.Rules
                or SessionVerb.PromptSet or SessionVerb.PromptAttachment => string.IsNullOrWhiteSpace(command.Argument),
            SessionVerb.Web => WebToolArguments.IsReport(command.Argument),
            SessionVerb.Access => string.IsNullOrWhiteSpace(command.Argument) || command.Argument.Trim() == "default",
            SessionVerb.Describe => ResourceModelArguments.TryParse(command.Argument, out var resource, out _)
                && resource.Action is ResourceModelArguments.Action.List or ResourceModelArguments.Action.Show,
            SessionVerb.Compact => CompactionSummaryArguments.IsSummaryCommand(command.Argument)
                || CompactionSummaryArguments.IsAutomaticCommand(command.Argument),
            SessionVerb.Approval => (ApprovalModelArguments.IsModelCommand(command.Argument)
                && ApprovalModelArguments.TryParse(command.Argument, out var model, out _)
                && model.Show)
                || (ExtendedApprovalArguments.IsExtendedCommand(command.Argument)
                && ExtendedApprovalArguments.TryParse(command.Argument, out var extended, out _)
                && extended.Kind == ExtendedApprovalArguments.Kind.Show),
            _ => false
        });

    internal bool TryRunWhileBusy(SessionCommand command)
    {
        _recall.Close();
        switch (command.Verb)
        {
            case SessionVerb.Retry:
                Error("A model request cannot be retried while a turn or compaction is running.");
                return true;
            case SessionVerb.Help:
                Publish(new HelpRequested(PluginHelp()));
                return true;
            case SessionVerb.Status:
                ShowStatus(command.Argument);
                return true;
            case SessionVerb.Stats:
                ShowStats(command.Argument);
                return true;
            case SessionVerb.Todos:
                _preferences.ChangeTodos(command.Argument);
                return true;
            case SessionVerb.Sessions:
                ShowSessions(command.Argument);
                return true;
            case SessionVerb.Agents:
                ChangeAgents(command.Argument);
                return true;
            case SessionVerb.Tokens:
                _preferences.ChangeEstimatedTokens(command.Argument);
                return true;
            case SessionVerb.Verbose:
                _preferences.ChangeVerbose(command.Argument);
                return true;
            case SessionVerb.StatusLine:
                _preferences.ChangeStatusLine(command.Argument);
                return true;
            case SessionVerb.Btw:
                if (string.IsNullOrWhiteSpace(command.Argument))
                {
                    ShowSideQuestion();
                }
                else
                {
                    AskSide(command.Argument.Trim());
                }

                return true;
            case SessionVerb.Attach:
                AttachImage(command.Argument);
                return true;
            case SessionVerb.Cd:
                Note(_workspace.Root);
                return true;
            case SessionVerb.Trust:
                ShowTrust();
                return true;
            case SessionVerb.Notify:
                Note(OperatorNotifyArguments.Format(_settings.OperatorNotify));
                return true;
            case SessionVerb.Formatters:
                Note(FormatterArguments.Format(_settings.Formatter, _formatter.Status()));
                return true;
            case SessionVerb.Topic:
                _topic.Handle(command.Argument);
                return true;
            case SessionVerb.Estimator:
                ChangeEstimator(command.Argument);
                return true;
            case SessionVerb.NativeTools:
                ChangeNativeTools(command.Argument);
                return true;
            case SessionVerb.Tools:
                ShowTools();
                return true;
            case SessionVerb.Skills:
                ShowSkills();
                return true;
            case SessionVerb.Web:
                ShowWeb();
                return true;
            case SessionVerb.Rules:
                _operator.ChangeRules(command.Argument);
                return true;
            case SessionVerb.PromptSet:
                ChangePromptSet(command.Argument);
                return true;
            case SessionVerb.PromptAttachment:
                ChangePromptAttachments(command.Argument);
                return true;
            case SessionVerb.Access:
                _access.Change(command.Argument);
                return true;
            case SessionVerb.Describe:
                _resourceModels.Handle(command.Argument);
                return true;
            case SessionVerb.Compact:
                _compaction.ChangeSummary(command.Argument);
                return true;
            case SessionVerb.Approval:
                ChangeApproval(command.Argument);
                return true;
            case SessionVerb.Theme:
                var name = command.Argument.Trim();
                if (name.Length == 0)
                {
                    ShowTheme();
                }
                else if (!TryReloadTheme(name))
                {
                    ApplyTheme(name);
                }

                return true;
            default:
                return false;
        }
    }

    private void ClearDeferredStops()
    {
        if (_deferredStops.Count == 0)
        {
            return;
        }

        _deferredStops.Clear();
        ShowQueue();
    }

    private async Task<bool> DrainDeferredStopAsync(CancellationToken cancellationToken)
    {
        var exit = false;
        while (_deferredStops.Count > 0)
        {
            var pending = _deferredStops[0];
            _deferredStops.RemoveAt(0);
            ShowQueue();
            if (exit)
            {
                continue;
            }

            if (_turnActive)
            {
                _turnSource?.Cancel();
                await FinishTurnAsync(cancellationToken);
            }

            if (_compacting)
            {
                RefuseCommand(pending);
                continue;
            }

            var handled = await TryHandleCommandAsync(pending, cancellationToken);
            exit |= handled.Exit;
        }

        return exit;
    }

    private async Task<bool> StartTurnIfQueuedAsync(CancellationToken cancellationToken)
    {
        if (_turnActive)
        {
            return false;
        }

        var next = _queue.DrainContent();
        ShowQueue();
        if (next is not null)
        {
            await StartTurnAsync(next, cancellationToken, attachPendingImages: false, fromQueue: true);
        }

        return false;
    }

    private Task StartTurnAsync(
        string input,
        CancellationToken cancellationToken,
        bool attachPendingImages = true,
        bool resumePursuit = false,
        Func<CancellationToken, Task<TurnResult>>? retryFailedRequest = null,
        IReadOnlyList<ChatItem>? retryTranscript = null) =>
        StartTurnAsync(SessionContent.Legacy(input), cancellationToken, attachPendingImages, resumePursuit,
            retryFailedRequest, retryTranscript);

    private async Task StartTurnAsync(
        SessionContent input,
        CancellationToken cancellationToken,
        bool attachPendingImages = true,
        bool resumePursuit = false,
        Func<CancellationToken, Task<TurnResult>>? retryFailedRequest = null,
        IReadOnlyList<ChatItem>? retryTranscript = null,
        bool fromQueue = false)
    {
        var content = input;
        ChatMessage? user = null;
        if (retryFailedRequest is null)
        {
            ClearFailedRequestRetry();
        }
        else
        {
            _transcript = [.. retryTranscript ?? throw new ArgumentNullException(nameof(retryTranscript))];
            _retryFailedRequest = retryFailedRequest;
        }

        // A resumed pursuit sends no new user message; its first segment starts
        // from the continuation message the run adds.
        if (!resumePursuit && retryFailedRequest is null)
        {
            content = attachPendingImages ? _media.AttachPendingImages(input, CurrentOrigin) : input;
            // Queued submissions were validated together before acceptance.
            // The outbound projection can fall back to labels after a model change.
            if (!fromQueue && !_media.Validate(content, CurrentOrigin, CurrentResourceLimits, out var resourceError))
            {
                Error(resourceError);
                return;
            }

            var resources = _media.Take(content, fromQueue);
            content = await _hooks.OnUserMessageAsync(content, cancellationToken);
            _media.Commit(resources);
            Publish(new UserMessageSent(content.ToLegacyText()) { Content = content });
            user = content.ToMessage(ChatRole.User);
            _transcript.Add(user);
            _archive.Commit([user]);
        }

        _pursueResume = resumePursuit;
        var turnSource = new CancellationTokenSource();
        _turnSource = turnSource;
        _turnActive = true;
        Volatile.Write(ref _providerUsage, Volatile.Read(ref _providerUsage).NextTurn());
        _usage.StartTurn(_settings.ContextWindow);

        _turnUserText = content.Text;
        _turnFault = null;
        _turnFailureSummary = null;
        _turnFailureDetails = null;
        _turnModelCallsBaseline = _ledger.ModelCalls;
        _turnToolCallsBaseline = _ledger.ToolCalls;
        _parentModelContext = null;
        _childParentPlanMode = InPlanCeiling;
        _childSlots.Dispose();
        _childSlots = new SemaphoreSlim(_settings.Agents.MaxConcurrent, _settings.Agents.MaxConcurrent);
        _sharedBudget = new SharedTurnBudget(
            _pursue is { Status: PursueStatus.Active } ? _settings.PursueLimits.ToTurnLimits() : _settings.ExecutionBudget,
            _events.PublishTurnBudget);
        try
        {
            await _hooks.OnTurnStartedAsync(
                new PluginTurn(_sessionId, CurrentModeName(), content.Text),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _turnActive = false;
            turnSource.Dispose();
            _turnSource = null;
            _turnUserText = null;
            throw;
        }

        if (user is not null)
        {
            _recall.Open(user, content, CurrentOrigin, _transcript.Count, turnSource);
        }
        _events.StartTurn(_settings.Provider.Value, _settings.Model, CurrentModeName());
        Publish(new TurnStarted());
        _events.StartTurnBudget(_sharedBudget);
        CheckpointSession();
        using (BeginOrigin(null))
        {
            var capture = _inputCapture.Value;
            _inputCapture.Value = null;
            try
            {
                _turnTask = ExecuteTurnAsync(turnSource.Token);
            }
            finally
            {
                _inputCapture.Value = capture;
            }
        }
    }

    private async Task RetryFailedRequestAsync(string argument, CancellationToken cancellationToken)
    {
        if (argument.Length > 0)
        {
            Error("Usage: /retry");
            return;
        }

        if (_lastStop != TurnStopReason.Failed
            || _retryFailedRequest is not { } retry
            || _lastFailedUserText is not { } userText
            || _retryTranscript is not { } transcript)
        {
            Error("There is no failed model request to retry.");
            return;
        }

        _retryFailedRequest = null;
        _lastFailedUserText = null;
        _retryTranscript = null;
        await StartTurnAsync(
            userText,
            cancellationToken,
            attachPendingImages: false,
            retryFailedRequest: retry,
            retryTranscript: transcript);
    }

    private void ClearFailedRequestRetry()
    {
        _retryFailedRequest = null;
        _retryTranscript = null;
        _lastFailedUserText = null;
    }

    public PursueState? GetPursue() => _pursue;

    public PursueCheckPage ListPursueChecks(int after = 0, int limit = 50)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        var state = _pursue;
        var history = state?.History ?? [];
        var checks = history.Skip(after).Take(limit).ToArray();
        var next = Math.Min(after, history.Count) + checks.Length;
        return new PursueCheckPage(state?.Id, checks, next, next < history.Count);
    }

    public PursueCheckRecord? GetPursueCheck(string id) =>
        _pursue?.History.FirstOrDefault(check => string.Equals(check.Id, id, StringComparison.Ordinal));

    private void ShowPursue() => Publish(new PursueChanged(_pursue));

    /// <summary>
    /// Replaces the pursued objective and tells every client. A stop is saved
    /// when it comes from an operator command, so a restart finds it.
    /// </summary>
    private void SetPursue(PursueState? state, bool save)
    {
        _pursue = state;
        Publish(new PursueChanged(state));
        if (save && HasConversation())
        {
            try
            {
                SaveSession();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Note("Pursuit state could not be saved: " + exception.Message);
            }
        }
    }

    private async Task ChangePursueAsync(string argument, CancellationToken cancellationToken)
    {
        if (!PursueArguments.TryParse(argument, out var request, out var parseError))
        {
            Error(parseError);
            return;
        }

        switch (request.Action)
        {
            case PursueArguments.Action.Show:
                ShowPursueStatus();
                return;
            case PursueArguments.Action.Pause:
                PausePursue();
                return;
            case PursueArguments.Action.Clear:
                ClearPursue();
                return;
            default:
                break;
        }

        if (_turnActive || _compacting)
        {
            Error("Finish the current turn before using /pursue " + argument.Split(' ', 2)[0].ToLowerInvariant() + ".");
            return;
        }

        switch (request.Action)
        {
            case PursueArguments.Action.Start:
                await StartPursueAsync(request.Value!, cancellationToken);
                return;
            case PursueArguments.Action.Resume:
                await ResumePursueAsync(cancellationToken);
                return;
            case PursueArguments.Action.Limit:
                _pursueSettings.ChangeLimit(request.Value!, request.Number);
                return;
            case PursueArguments.Action.Compaction:
                _pursueSettings.ChangeCompaction(request);
                return;
            default:
                _pursueSettings.ChangeModel(request);
                return;
        }
    }

    private async Task StartPursueAsync(string objective, CancellationToken cancellationToken)
    {
        var text = objective.Trim();
        if (text.Length > PursueState.MaximumObjectiveCharacters)
        {
            Error($"The objective is longer than {PursueState.MaximumObjectiveCharacters} characters.");
            return;
        }

        var previous = _pursue;
        _pursue = PursueState.Start(text).BeginRun();
        ShowPursue();
        try
        {
            await StartTurnAsync(text, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            SetPursue(previous, save: false);
            throw;
        }
    }

    private async Task ResumePursueAsync(CancellationToken cancellationToken)
    {
        if (_pursue is not { Status: PursueStatus.Paused or PursueStatus.Blocked } previous)
        {
            Error("There is no paused or blocked objective to resume.");
            return;
        }

        _pursue = previous.BeginRun();
        ShowPursue();
        try
        {
            await StartTurnAsync(previous.Objective, cancellationToken, attachPendingImages: false, resumePursuit: true);
        }
        catch (OperationCanceledException)
        {
            SetPursue(previous, save: false);
            throw;
        }
    }

    private void PausePursue()
    {
        switch (_pursue)
        {
            case null:
                Error("There is no objective to pause.");
                return;
            case { Status: PursueStatus.Active }:
                Error("The turn is still running.");
                return;
            case { Status: PursueStatus.Paused } paused:
                SetPursue(
                    paused.Stopped(PursueStatus.Paused, PursueReasonCodes.UserPaused, "Paused by the operator."),
                    save: true);
                Note("Pursuit paused. Use /pursue resume to continue.");
                return;
            case var other:
                Error("The objective is " + PursueState.StatusToken(other.Status) + "; there is nothing to pause.");
                return;
        }
    }

    private void ClearPursue()
    {
        if (_pursue is null)
        {
            Note("There is no objective.");
            return;
        }

        if (_pursue.Status == PursueStatus.Active)
        {
            Error("The turn is still running.");
            return;
        }

        SetPursue(null, save: true);
        Note("Objective cleared.");
    }

    public PursueConfiguration GetPursueConfiguration() => new(_settings.PursueModel, _settings.PursueLimits);

    private void ShowPursueStatus() =>
        Publish(new DocumentWritten(PursueReport.Build(_pursue, GetPursueConfiguration())));

    private void RunPursueWhileBusy(SessionCommand command, string trimmed)
    {
        _recall.Close();
        if (!PursueArguments.TryParse(command.Argument, out var request, out _))
        {
            RefuseCommand(trimmed);
            return;
        }

        switch (request.Action)
        {
            case PursueArguments.Action.Show:
                ShowPursueStatus();
                return;
            case PursueArguments.Action.Pause or PursueArguments.Action.Clear when !_compacting:
                _deferredStops.Add(trimmed);
                ShowQueue();
                TryInterrupt();
                return;
            default:
                RefuseCommand(trimmed);
                return;
        }
    }

    private ChatMessage BuildPursueContinuation(PursueState state, int remainingContinuations, bool resumed)
    {
        var context = new PursuePromptContext(
            state.Objective,
            Reason: state.Reason.Length == 0 ? string.Empty : "Checker finding: " + state.Reason,
            NextStep: state.NextStep.Length == 0 ? "Review the objective and decide what is left." : state.NextStep,
            RemainingContinuations: remainingContinuations == int.MaxValue
                ? "unlimited"
                : remainingContinuations.ToString(CultureInfo.InvariantCulture),
            Resumed: resumed ? "yes" : string.Empty);
        var text = _prompts.ComposeNamed(
            PromptNames.PursueContinue,
            _prompts.PursueContinue,
            new PromptBinding(Session: CurrentPromptContext(), Placeholders: _placeholders, Pursue: context));
        return new ChatMessage(ChatRole.User, PursuePrompt.ContinuationMarker + "\n" + text);
    }

    private async Task<PursueCheck> CheckPursueAsync(
        IReadOnlyList<ChatItem> transcript,
        PursueState state,
        PursueHostAdapter host,
        CancellationToken cancellationToken)
    {
        HarnessSettings selected;
        try
        {
            selected = _settings.ForPursue();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            return PursueCheck.Failed(PursueCheckFailure.Request, "The pursue check could not start: " + exception.Message);
        }

        using var estimation = BeginEstimation(selected);
        var context = CurrentPromptContext().WithMode("pursue");
        var system = _prompts.ComposePursue(context, _placeholders);
        var marker = Guid.NewGuid().ToString("N");
        var userParts = _prompts.ComposeNamed(
            PromptNames.PursueUser,
            _prompts.PursueUser,
            new PromptBinding(
                Session: context,
                Placeholders: _placeholders,
                Pursue: new PursuePromptContext(state.Objective, marker, CurrentModeName())))
            .Split(marker, StringSplitOptions.None);

        // Repeated conversation placeholders in the template and its attachments share the input budget.
        var reserve = Math.Min(PursueOutputReserveTokens, selected.ContextWindow / 4);
        var available = ((long)selected.ContextWindow - reserve) * 3 - system.Length
            - userParts.Sum(part => (long)part.Length);
        if (available < 0)
        {
            return PursueCheck.Failed(
                PursueCheckFailure.Overflow,
                "The pursue checker prompt does not fit in the model's context.");
        }

        var budget = (int)Math.Clamp(available / Math.Max(1, userParts.Length - 1), 0, int.MaxValue);
        var conversation = host.GetCheckerConversation(transcript);
        var rendering = PursueConversation.Render(conversation, budget);
        if (rendering.Omitted)
        {
            // Summarize the older entries instead of dropping them; if that
            // fails the oldest entries are dropped as before.
            var compacted = await CompactForPursueAsync(conversation, selected, cancellationToken);
            if (compacted is not null)
            {
                rendering = PursueConversation.Render(compacted, budget);
                host.RememberCheckerConversation(transcript, compacted);
            }
        }

        if (!rendering.Fits)
        {
            return PursueCheck.Failed(
                PursueCheckFailure.Overflow,
                "The pursue checker prompt and newest conversation entry do not fit in the model's context.");
        }

        var user = string.Join(rendering.Text, userParts);
        var request = new ChatRequest(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user)],
            [],
            SideThinking(_settings.PursueModel.ThinkingEffort, selected.ActiveModel).ToReasoningOptions(selected.ActiveModel));
        IStreamingChatClient? client = null;
        var owned = false;
        ChatResponse response;
        try
        {
            client = CreateClient(selected, PluginHttpPurpose.Pursue);
            owned = !ReferenceEquals(client, _models.Work);
            var checkClient = WithModelHooks(client, PluginModelPurpose.Pursue);
            response = await SessionRetry.RunAsync(
                async token =>
                {
                    var assembler = new ChatStreamAssembler();
                    await foreach (var streamEvent in checkClient.StreamAsync(request, token))
                    {
                        assembler.Apply(streamEvent);
                    }

                    return assembler.ToResponse();
                },
                _settings.Retry.ToOptions(),
                attempt => Publish(new RetryScheduled(attempt)),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return PursueCheck.Failed(PursueCheckFailure.Request, "The pursue check failed: " + ModelRequestFailure.Describe(exception));
        }
        finally
        {
            if (owned)
            {
                DisposeClient(client);
            }
        }

        lock (_usageGate)
        {
            _ledger.RecordChildUsage(1, 0, response.Usage);
            _usage.RecordReasoning(response.Usage?.ReasoningTokenCount);
        }

        if (!SideQuestion.TryReadAnswer(response, out var answer, out var ignoredToolCall))
        {
            return PursueCheck.Failed(
                PursueCheckFailure.Invalid,
                ignoredToolCall
                    ? "The pursue model asked for a tool instead of judging the objective."
                    : "The pursue model returned no text.",
                response.Usage);
        }

        return PursueVerdictParser.TryParse(answer, rendering.Entries, out var verdict, out var parseError)
            ? PursueCheck.Verdicted(verdict, response.Usage, rendering.Entries.Count) with
            {
                Evidence = rendering.Evidence.Where(entry => verdict.Evidence.Contains(entry.Number)).ToArray()
            }
            : PursueCheck.Failed(PursueCheckFailure.Invalid, "The pursue model gave an unusable verdict: " + parseError, response.Usage);
    }

    private const int PursueOutputReserveTokens = 8192;

    /// <summary>
    /// Folds older entries into one summary for the checker, with the pursue
    /// compaction model when set, else the session compaction model when one is
    /// on, else the checker's own model.
    /// Returns null when nothing was compacted or the summary call failed.
    /// </summary>
    private async Task<IReadOnlyList<ChatItem>?> CompactForPursueAsync(
        IReadOnlyList<ChatItem> transcript,
        HarnessSettings checker,
        CancellationToken cancellationToken)
    {
        HarnessSettings summarySelection;
        try
        {
            summarySelection = _settings.PursueModel.Compaction.HasSelection
                ? _settings.ForCompaction(_settings.PursueModel.Compaction)
                : _settings.CompactionModel.Enabled
                    ? _settings.ForCompaction(_settings.CompactionModel)
                    : checker;
            var thinking = _settings.PursueModel.Compaction.HasSelection
                ? _settings.PursueModel.Compaction.ThinkingEffort
                : _settings.CompactionModel.Enabled
                    ? _settings.CompactionModel.ThinkingEffort
                    : _settings.PursueModel.ThinkingEffort;
            summarySelection = summarySelection.WithThinkingEffort(SideThinking(thinking, summarySelection.ActiveModel));
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            Note("The pursue summary model is unavailable: " + exception.Message);
            return null;
        }

        var limits = LimitsFor(checker, summarySelection);
        var facts = CurrentPromptContext();
        IStreamingChatClient? summaryClient = null;
        try
        {
            summaryClient = CreateClient(summarySelection.WithOutputTokenCap(limits.SummaryOutputCap()), PluginHttpPurpose.PursueCompaction);
            var budgeted = new ChildSummaryClient(
                WithModelHooks(summaryClient, PluginModelPurpose.PursueCompaction), _sharedBudget);
            var compactor = new ContextCompactor(
                budgeted,
                _settings.Retry.ToOptions(),
                attempt => Publish(new RetryScheduled(attempt)),
                systemText: () => ComposeCompactionSystem(facts),
                reportResponse: (response, _) =>
                {
                    lock (_usageGate)
                    {
                        _ledger.RecordChildUsage(1, 0, response.Usage);
                        _usage.RecordReasoning(response.Usage?.ReasoningTokenCount);
                    }

                    return Task.CompletedTask;
                },
                userText: (conversation, todoText, prior) => ComposeCompactionUser(conversation, todoText, prior, facts),
                reasoning: summarySelection.ThinkingEffort.ToReasoningOptions(summarySelection.ActiveModel),
                requireDefaultStructure: RequiresCompactionStructure);
            var result = await compactor.CompactAsync(transcript, string.Empty, limits, cancellationToken);
            return result.Compacted ? result.Transcript : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Note("The pursue summary failed, so older entries were dropped instead: " + ModelRequestFailure.Describe(exception));
            return null;
        }
        finally
        {
            DisposeClient(summaryClient);
        }
    }

    private sealed class SettingsHostAdapter(CodingSession session) : IReviewerHost, ICompactionHost, IResourceModelHost, ITopicHost, IPursueSettingsHost, IPreferencesHost, IOperatorSettingsHost, IAccessHost
    {
        public HarnessSettings Settings
        {
            get => session._settings;
            set => session._settings = value;
        }

        public HarnessSettings Persisted
        {
            get => session._persisted;
            set => session._persisted = value;
        }

        public bool TurnActive => session._turnActive;

        public bool CompactionRunning => session._compactSource is not null;

        public bool SettingsBusy => session.SettingsBusy;

        public void UpdatePersisted(Func<HarnessSettings, HarnessSettings> change) =>
            session.UpdatePersistedSettings(change);

        public void SaveSettings(Func<HarnessSettings, HarnessSettings> change) => session.SaveSettings(change);

        public void Note(string text) => session.Note(text);

        public void ReportAccess(AccessListing listing) => session.Publish(new AccessReported(listing));

        public void Error(string text) => session.Error(text);

        public void Deferred(string note) => session.Deferred(note);

        public void KeepActive(string note) => session.KeepActive(note);

        public void RebuildExecutors() => session.RebuildExecutors();

        public void RefreshSlashCommands() => session.RefreshSlashCommands();

        public void RefreshChrome() => session.RefreshChrome();

        public void PublishOptions() => session.PublishOptions();

        public void PublishPreferences() => session.PublishPreferences();

        public void SetVerbose(VerboseTarget target, bool enabled) => session.SetVerbose(target, enabled);

        public void ShowTodoList() => session.ShowTodoList();

        public Workspace Workspace => session._workspace;

        public CrystalHome Home => session._home;

        public bool TurnOrCompactionRunning => session._turnActive || session._compactSource is not null;

        public bool TrySetDirectoryAccess(string path, string mode, out string error) =>
            session.TrySetDirectoryAccess(path, mode, out error);

        public bool TryResolveDirectoryAccess(string path, string mode, out DirectoryAccess rule, out string error) =>
            session.TryResolveDirectoryAccess(path, mode, out rule, out error);

        public void AccessRemoved()
        {
            session.ReplaceLiveSystem();
            session.SaveSession();
        }

        public IReadOnlyList<FormatterEntryStatus> FormatterStatus() => session._formatter.Status();

        public Task<string?> TestNotificationAsync(CancellationToken cancellationToken) =>
            session._notifier.TestAsync(cancellationToken);

        public void ReloadPrompts() => session.ReloadPrompts();

        public ResourceTrimResult TrimResources(int keep, bool includeUserResources) =>
            session._resourceTrimmer.Trim(session._transcript, session._media.ImageSnapshot(), session._media.ResourceSnapshot(),
                keep, includeUserResources);

        public IReadOnlyList<PluginStatusFieldRegistration> PluginStatusFields => session._loadedPlugins.StatusFields;

        public bool TryPrepareClient(
            ApprovalModelSettings settings,
            bool extended,
            out IStreamingChatClient? client,
            out string error) =>
            session.TryPrepareReviewerClient(settings, extended, out client, out error);

        public void ReplaceClient(bool extended, ApprovalModelSettings settings, IStreamingChatClient? client) =>
            session.ReplaceReviewerClient(extended, settings, client);

        public bool TryPrepareCompactionClient(
            CompactionModelSettings settings,
            out IStreamingChatClient? client,
            out string error) =>
            session.TryPrepareCompactionClient(settings, out client, out error);

        public void ReplaceCompactionClient(CompactionModelSettings settings, IStreamingChatClient? client) =>
            session.ReplaceCompactionClient(settings, client);

        public void EnsureCompactionClient() => session.EnsureCompactionClient();

        void IResourceModelHost.ReleaseDescriptionClient(ResourceKind kind) => session._models.ReleaseDescription(kind);

        public void StartNaming(bool announce) => session.StartTopic(announce);

        public void ShowStatus() => session.ShowPursueStatus();

        public void SaveTopicChange() => session.SaveTopicChange();

        public void Refuse(string command) => session.RefuseCommand(command);

        public void RefreshCompactor() => session._compactor = session.CreateCompactor(session.CompactionReasoning());

        public void DiscardClient(IStreamingChatClient? client)
        {
            if (client is not null && !ReferenceEquals(client, session._models.Work))
            {
                DisposeClient(client);
            }
        }
    }

    private sealed class PursueHostAdapter(CodingSession session) : IPursueHost
    {
        private IReadOnlyList<ChatItem> _summarySource = [];
        private IReadOnlyList<ChatItem> _summaryConversation = [];

        public bool HasQueuedInput => session._queue.Count > 0 || session._deferredStops.Count > 0;

        public Task<TurnResult> RunSegmentAsync(
            IReadOnlyList<ChatItem> input,
            TurnLimits limits,
            CancellationToken cancellationToken) =>
            session.ExecuteSegmentAsync(input, limits, cancellationToken);

        public Task<PursueCheck> CheckAsync(
            IReadOnlyList<ChatItem> transcript,
            PursueState state,
            CancellationToken cancellationToken) =>
            session.CheckPursueAsync(transcript, state, this, cancellationToken);

        public IReadOnlyList<ChatItem> GetCheckerConversation(IReadOnlyList<ChatItem> transcript)
        {
            if (_summarySource.Count > 0 && transcript.Count >= _summarySource.Count
                && _summarySource.SequenceEqual(transcript.Take(_summarySource.Count), ReferenceEqualityComparer.Instance))
            {
                return [.. _summaryConversation, .. transcript.Skip(_summarySource.Count)];
            }

            _summarySource = [];
            _summaryConversation = [];
            return transcript;
        }

        public void RememberCheckerConversation(
            IReadOnlyList<ChatItem> source,
            IReadOnlyList<ChatItem> compacted)
        {
            _summarySource = [.. source];
            _summaryConversation = compacted;
        }

        public bool TryReserveCheck() => session._sharedBudget?.TryModelCall() ?? true;

        public ChatMessage BuildContinuation(PursueState state, int remainingContinuations, bool resumed) =>
            session.BuildPursueContinuation(state, remainingContinuations, resumed);

        public void CommitContinuation(ChatMessage message) => session.CommitTurnItems([message]);

        public BackgroundTaskSnapshot? FindTask(string taskId) =>
            session._backgroundTasks.TryGetSnapshot(taskId, out var snapshot) ? snapshot : null;

        public async Task<bool> WaitForTaskOrInputAsync(
            IReadOnlyList<string> taskIds,
            CancellationToken cancellationToken)
        {
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var queued = session._queue.WhenNotEmpty();
            var finished = session._backgroundTasks.WaitAnyAsync(taskIds, includeCompleted: true, waiting.Token);
            if (await Task.WhenAny(queued, finished) == queued)
            {
                await waiting.CancelAsync();
                try
                {
                    await finished;
                }
                catch (OperationCanceledException) when (waiting.IsCancellationRequested)
                {
                }

                return true;
            }

            await finished;
            return false;
        }

        public void Publish(PursueState state)
        {
            session.SetPursue(state, save: false);
            session.SetActivity(state.Phase switch
            {
                PursuePhase.Checking => SessionActivity.CheckingObjective,
                PursuePhase.Waiting => SessionActivity.WaitingForTask,
                PursuePhase.Working => SessionActivity.WaitingForModel,
                _ => SessionActivity.Idle
            });
        }

        public void Publish(PursueChecked checkedEvent)
        {
            session.CheckpointSession();
            session.Publish(checkedEvent);
        }

        public void Note(string text) => session.Note(text);

        public void Error(string text) => session.Error(text);
    }

    private string CurrentModeName() => _customMode ?? (_planMode ? "plan" : "work");

    private PluginModelPurpose CurrentModelPurpose() =>
        _planMode ? PluginModelPurpose.Plan : PluginModelPurpose.Work;

    private Task<IReadOnlyList<ChatItem>> PrepareOutboundAsync(
        IReadOnlyList<ChatItem> items,
        CancellationToken cancellationToken) =>
        _hooks.PrepareModelAsync(
            CurrentModelPurpose(),
            items,
            ImageMediaTypes(),
            AcceptsSessionImages,
            cancellationToken);

    private Task ReportModelResponseAsync(
        PluginModelPurpose purpose,
        ChatResponse response,
        CancellationToken cancellationToken)
    {
        if (response.Candidates.Count == 0)
        {
            return Task.CompletedTask;
        }

        var candidate = response.Candidates[0];
        return _hooks.OnModelResponseAsync(
            purpose,
            candidate.FinishReason,
            candidate.Items,
            response.Usage,
            ImageMediaTypes(),
            cancellationToken).AsTask();
    }

    private Dictionary<int, string> ImageMediaTypes()
    {
        var images = _media.ImageSnapshot();
        var mediaTypes = new Dictionary<int, string>(images.Count);
        foreach (var pair in images)
        {
            mediaTypes.Add(pair.Key, pair.Value.MimeType);
        }

        return mediaTypes;
    }

    private IToolExecutor CurrentTextExecutor() =>
        _customMode is not null && _customExecutors.TryGetValue(_customMode, out var custom)
            ? custom.Text
            : _planMode ? _planExecutor : _workExecutor;

    private IMultimodalToolExecutor CurrentMultimodalExecutor() =>
        _customMode is not null && _customExecutors.TryGetValue(_customMode, out var custom)
            ? custom.Image
            : _planMode ? _planMultimodalExecutor : _workMultimodalExecutor;

    private async Task<TurnResult> ExecuteTurnAsync(CancellationToken cancellationToken)
    {
        using var estimation = BeginEstimation(_settings);
        _chromeEstimator = (_settings, estimation.Resolved);
        PublishChangedChrome();
        return await ExecuteEstimatedTurnAsync(cancellationToken);
    }

    private Task<TurnResult> ExecuteEstimatedTurnAsync(CancellationToken cancellationToken)
    {
        if (_retryFailedRequest is { } retry)
        {
            _retryFailedRequest = null;
            return retry(cancellationToken);
        }

        if (_pursue is { Status: PursueStatus.Active } pursuit)
        {
            var run = new PursueRun(new PursueHostAdapter(this), _settings.PursueLimits, pursuit);
            return run.RunAsync(_transcript, _pursueResume, cancellationToken);
        }

        return ExecuteSegmentAsync(_transcript, _settings.ExecutionBudget, cancellationToken);
    }

    private Task<TurnResult> ExecuteSegmentAsync(
        IReadOnlyList<ChatItem> input,
        TurnLimits limits,
        CancellationToken cancellationToken)
    {
        if (_models.Multimodal is not null)
        {
            var client = _models.Multimodal;
            var executor = CurrentMultimodalExecutor();
            var reasoning = CurrentReasoning();
            var retry = _settings.Retry.ToOptions();
            var resources = new TurnResources(_media, _resourceTrimmer, _settings.EffectiveResourceTrim,
                AcceptsSessionImages, CurrentResourceLimits);

            Task<TurnResult> Run(
                IReadOnlyList<ChatItem> transcript,
                CancellationToken token,
                MultimodalChatRequest? initialRequest = null)
            {
                var turn = new MultimodalStreamingTurn(
                    client,
                    executor,
                    limits,
                    resources,
                    this,
                    reasoning,
                    CompactRoundAsync,
                    retry,
                    CommitTurnItems,
                    PrepareOutboundAsync,
                    (response, responseToken) => ReportModelResponseAsync(CurrentModelPurpose(), response, responseToken),
                    _sharedBudget,
                    (request, failedTranscript) =>
                    {
                        if (_pursue is { Status: PursueStatus.Active })
                        {
                            return;
                        }

                        var savedTranscript = failedTranscript.ToArray();
                        _retryTranscript = savedTranscript;
                        _retryFailedRequest = retryToken => Run(savedTranscript, retryToken, request);
                    });
                return turn.RunAsync(transcript, token, initialRequest);
            }

            return Run(input, cancellationToken);
        }

        var textClient = _models.Work;
        var textExecutor = CurrentTextExecutor();
        var textReasoning = CurrentReasoning();
        var textRetry = _settings.Retry.ToOptions();

        Task<TurnResult> RunText(
            IReadOnlyList<ChatItem> transcript,
            CancellationToken token,
            ChatRequest? initialRequest = null)
        {
            var turn = new StreamingTurn(
                textClient,
                textExecutor,
                limits,
                this,
                textReasoning,
                CompactRoundAsync,
                textRetry,
                CommitTurnItems,
                PrepareOutboundAsync,
                (response, responseToken) => ReportModelResponseAsync(CurrentModelPurpose(), response, responseToken),
                _sharedBudget,
                (request, failedTranscript) =>
                {
                    if (_pursue is { Status: PursueStatus.Active })
                    {
                        return;
                    }

                    var savedTranscript = failedTranscript.ToArray();
                    _retryTranscript = savedTranscript;
                    _retryFailedRequest = retryToken => RunText(savedTranscript, retryToken, request);
                });
            return turn.RunAsync(transcript, token, initialRequest);
        }

        return RunText(input, cancellationToken);
    }

    private bool HasReferencedImages()
    {
        var images = _media.ImageSnapshot();
        return images.Count > 0 && (
            _queue.Contents().Any(content => ReferencesImage(content, images))
            || _transcript.Any(item => item switch
            {
                ChatMessage message when message.Role == ChatRole.User => ReferencesImage(SessionContent.FromMessage(message), images),
                ToolResult result => ReferencesImage(SessionContent.FromToolResult(result), images),
                _ => false
            }));
    }

    private static bool ReferencesImage(SessionContent content, IReadOnlyDictionary<int, ImageAttachment> images) =>
        content.Attachments.Any(part => part.Kind == ResourceKind.Image && images.ContainsKey(part.Number));

    private IReadOnlyList<ChatItem> SideBaseSnapshot() =>
        _turnActive ? [.. _transcript] : _archive.Snapshot();

    private ContextCompactor CreateCompactor(ReasoningOptions? reasoning = null) =>
        CreateCompactor(() => ResolveSummaryClient(), reasoning);

    private ContextCompactor CreateCompactor(Func<IChatClient> client, ReasoningOptions? reasoning = null) =>
        new(
            client,
            _settings.Retry.ToOptions(),
            attempt => Publish(new RetryScheduled(attempt)),
            () => ApplyPluginPrompt(ComposeCompactionSystem(CurrentPromptContext()), "compaction"),
            (phase, text) => _hooks.FinishCompaction(phase, text),
            (items, token) => _hooks.PrepareModelAsync(
                PluginModelPurpose.Compaction,
                items,
                ImageMediaTypes(),
                false,
                token),
            (response, token) => ReportModelResponseAsync(
                PluginModelPurpose.Compaction,
                response,
                token),
            (conversation, todos, previous) => ComposeCompactionUser(conversation, todos, previous, CurrentPromptContext()),
            reasoning,
            RequiresCompactionStructure);

    private string ComposeCompactionSystem(PromptContext facts) =>
        _prompts.ComposeNamed(PromptNames.CompactionSystem, _prompts.CompactionSystem,
            CurrentPromptBinding(facts.WithMode("compaction")));

    private string ComposeCompactionUser(string conversation, string todos, string? previous, PromptContext facts) =>
        CompactionPrompt.UserText(conversation, todos, previous, CurrentPromptBinding(facts.WithMode("compaction")),
            _prompts.CompactionUser, _prompts.AttachmentsFor(PromptNames.CompactionUser));

    private bool RequiresCompactionStructure() =>
        CompactionPrompt.RequiresDefaultStructure(_prompts.CompactionUser, _prompts.AttachmentsFor(PromptNames.CompactionUser));

    /// <summary>
    /// Collects the finished turn: records its transcript, compacts when over
    /// budget, saves the session, and publishes <see cref="TurnFinished"/>.
    /// Settings chosen during the turn apply afterwards.
    /// </summary>
    public async Task FinishTurnAsync(CancellationToken cancellationToken = default)
    {
        if (_turnTask is null)
        {
            await ApplyPendingSettingsAsync(cancellationToken);
            return;
        }

        await CollectTurnAsync(_turnTask, cancellationToken);
        await ApplyPendingSettingsAsync(cancellationToken);
    }

    private async Task CollectTurnAsync(Task<TurnResult> turnTask, CancellationToken cancellationToken)
    {
        TurnResult? result = null;
        string? failure = null;
        try
        {
            result = await turnTask;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failure = exception.Message;
            _recall.Close();
            _turnFailureSummary = "The turn encountered an unexpected error.";
        }
        finally
        {
            _recall.EndTurn();
            _turnActive = false;
            _events.FinishTurnBudget();
            _turnTask = null;
            var source = _turnSource;
            _turnSource = null;
            source?.Dispose();
        }

        var stop = result?.StopReason ?? TurnStopReason.Failed;
        _events.FinishTurn(stop.Value);
        _lastStop = stop;
        if (_pursue is { Status: PursueStatus.Active } unfinished)
        {
            // A faulted run never reached its own stop, so it must not stay active.
            SetPursue(unfinished.Stopped(PursueStatus.Paused, PursueReasonCodes.RunFailed, "The run ended unexpectedly."), save: false);
        }

        var error = string.IsNullOrWhiteSpace(failure) ? _turnFault : failure;
        // Record the result before the plugin hook: a cancelled hook must not
        // leave the pre-turn transcript for Close to save over the checkpoint.
        if (result is not null)
        {
            _transcript = [.. result.Transcript];
            _media.AdvanceImageNumber();
            BindReviewConversation();
            lock (_usageGate)
            {
                _ledger.Record(result);
            }
        }

        if (stop == TurnStopReason.Failed && _turnFailureSummary is { } summary)
        {
            if (_retryFailedRequest is not null && _turnUserText is not null)
            {
                _lastFailedUserText = _turnUserText;
            }
            else
            {
                ClearFailedRequestRetry();
            }

            PublishRecallIfStripped();
            var recorded = new ErrorWritten(summary)
            {
                TurnFailure = true,
                Failure = _turnFailureDetails ?? new TurnFailureDetails(summary, null, null, summary)
            };
            _archive.Record(recorded.ToArchiveMessage());

            Error(recorded);
        }

        try
        {
            await _hooks.OnTurnFinishedAsync(
                new PluginTurn(
                    _sessionId,
                    CurrentModeName(),
                    _turnUserText ?? string.Empty,
                    stop.Value,
                    error),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            PublishRecallIfStripped();
            CheckpointSession();
            throw;
        }

        _turnUserText = null;
        _turnFault = null;
        _turnFailureSummary = null;
        _turnFailureDetails = null;
        PublishRecallIfStripped();
        if (result is null)
        {
            // Replace checkpoints taken during the faulted turn with the
            // state the next turn starts from.
            CheckpointSession();
            return;
        }

        if (result.StopReason == TurnStopReason.Completed)
        {
            try
            {
                await CompactIfNeededAsync(result, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Note("Compaction cancelled");
            }
        }

        SaveSession();
        var usage = _ledger.Usage ?? result.Usage;
        _usage.SetShown(usage, _ledger.CumulativeUsage);
        PublishChangedChrome();
        var reported = _usage.IncludeChildren(result);
        Publish(new TurnFinished(
            reported,
            usage,
            _ledger.CumulativeUsage,
            _settings.ContextWindow));
        // After TurnFinished: the turn footer clears the progress row, which
        // would otherwise hide Naming Topic as soon as it appears.
        if (result.StopReason == TurnStopReason.Completed)
        {
            if (_topicNaming.TryBeginAutomatic(_settings.TopicModel.Enabled))
            {
                StartTopic(announce: false);
            }
        }
    }

    private void PublishCacheUsage() => _events.PublishCacheUsage(ref _providerUsage);

    private void Publish(SessionEvent sessionEvent) => _events.Publish(sessionEvent, _children);

    private void Note(string text)
    {
        _recall.Close();
        Publish(new NoteWritten(text));
    }

    private void Error(string text) => Error(new ErrorWritten(text));

    private void Error(ErrorWritten error)
    {
        _recall.Close();
        _inputCapture.Value?.Fail(error.Text);
        Publish(error);
    }

    private void SetActivity(SessionActivity activity)
    {
        Publish(new ActivityChanged(activity));
    }

    private void ShowUsage(TokenUsage? usage, TokenUsage? cumulativeUsage) =>
        _usage.ShowUsage(usage, cumulativeUsage, _settings.ContextWindow);

    void ITurnObserver.OnStreamEvent(ChatStreamEvent streamEvent)
    {
        if (IsVisibleModelOutput(streamEvent))
        {
            _recall.Close();
        }

        Publish(new StreamReceived(streamEvent)
        {
            EstimatedTokens = EstimationScope.Current?.Progress(streamEvent)
        });
        UpdateTurnEstimator();
    }

    void ITurnObserver.OnRetry(SessionRetryAttempt attempt)
    {
        _recall.Close();
        EstimationScope.Current?.ResetStream();
        Publish(new RetryScheduled(attempt));
    }

    void ITurnObserver.OnModelRoundStarted()
    {
        EstimationScope.Current?.ResetStream();
        Publish(new ModelRoundStarted());
        UpdateTurnEstimator();
    }

    void ITurnObserver.OnModelRoundFinished(string reason, TokenUsage? usage)
    {
        Publish(new ModelRoundFinished(reason, usage));
        PublishChangedChrome();
    }

    void ITurnObserver.OnModelRoundClosed()
    {
        Publish(new ModelRoundClosed());
    }

    void ITurnObserver.OnToolCalls(IReadOnlyList<ToolCall> calls)
    {
        if (calls.Count > 0)
        {
            _recall.Close();
        }

        Publish(new ToolCallsIssued(calls));
    }

    void ITurnObserver.OnToolResults(IReadOnlyList<ToolResult> results)
    {
        Publish(new ToolResultsReceived(results));
        PromoteAfterTools();
    }

    void ITurnObserver.OnContextEstimated(int tokens)
    {
        _parentContextEstimated = true;
        Publish(new ContextEstimated(tokens));
    }

    private void UpdateTurnEstimator()
    {
        if (EstimationScope.Current is { } scope && _chromeEstimator.Resolved != scope.Resolved)
        {
            _chromeEstimator = (_settings, scope.Resolved);
            PublishChangedChrome();
        }
    }

    void ITurnObserver.OnContextAnchored(ContextAnchor anchor) => _contextAnchor = anchor;

    void ITurnObserver.OnFault(string message) =>
        CaptureTurnFault(message, message == CandidateRound.PauseLimitFault
            ? CandidateRound.PauseLimitFault
            : "The model returned an unexpected finish reason.");

    void ITurnObserver.OnFault(Exception exception)
    {
        var failure = SessionRetry.DescribeFailure(exception);
        CaptureTurnFault(exception.Message, failure.Summary);
        _turnFailureDetails = failure;
    }

    private void CaptureTurnFault(string message, string summary)
    {
        _recall.Close();
        _turnFault = message;
        _turnFailureSummary = summary;
        var rawNote = _hooks.TakeRawNote();
        if (rawNote is not null)
        {
            Note(rawNote);
        }
    }

    void ITurnObserver.OnReasoningUsed(long tokens)
    {
        _usage.RecordReasoning(tokens);
        _events.RecordReasoning(Guid.Empty, tokens);
    }

    void ITurnObserver.OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage)
    {
        if (contextUsage is null && turnCumulativeUsage is null)
        {
            return;
        }

        _parentContextEstimated = false;
        _usage.UpdateParent(contextUsage, turnCumulativeUsage);
    }

    private void OnSideQuestionChanged(object? sender, SideQuestionSnapshot snapshot) => Publish(snapshot);

    private void ShowSideQuestion()
    {
        if (!_sideQuestions.TryShow())
        {
            Error(SideQuestion.NoneToShow);
        }
    }

    private void AskSide(string question)
    {
        var sideBase = SideBaseSnapshot();
        var reasoning = CurrentReasoning();
        var turn = _sideQuestions.Begin(question);
        // The side question reports through events, not the input that asked it.
        var capture = _inputCapture.Value;
        _inputCapture.Value = null;
        try
        {
            _sideQuestions.Track(RunSideAsync(sideBase, turn, reasoning));
        }
        finally
        {
            _inputCapture.Value = capture;
        }
    }

    private async Task<IReadOnlyList<ChatItem>?> PrepareSideConversationAsync(
        IReadOnlyList<ChatItem> sideBase,
        IReadOnlyList<SideExchange> prior,
        string question,
        ContextCompactor compactor,
        CancellationToken cancellationToken)
    {
        var conversation = Microcompact(SideQuestion.Conversation(sideBase, CurrentSystemText()));
        var composed = SideQuestion.Compose(conversation, prior, question);
        if (!NeedsCompaction(composed, null))
        {
            return composed;
        }

        var outcome = await compactor.CompactAsync(
            conversation,
            _todos.Format(),
            CurrentLimits(),
            cancellationToken);
        if (outcome.Kind == CompactionKind.Applied || outcome.Kind == CompactionKind.Pruned)
        {
            conversation = outcome.Transcript;
        }

        composed = SideQuestion.Compose(conversation, prior, question);
        return NeedsCompaction(composed, null) ? null : composed;
    }

    private async Task RunSideAsync(
        IReadOnlyList<ChatItem> sideBase,
        SideQuestionTurn turn,
        ReasoningOptions? reasoning)
    {
        var cancellationToken = turn.CancellationToken;
        IStreamingChatClient? client = null;
        IStreamingChatClient? summaryClient = null;
        var owned = false;
        var ownedSummary = false;
        try
        {
            client = CreateClient(_settings, PluginHttpPurpose.SideQuestion);
            owned = !ReferenceEquals(client, _models.Work);
            var compactor = CreateCompactor(
                () =>
                {
                    if (summaryClient is null)
                    {
                        summaryClient = OpenSideCompactionClient(client, out ownedSummary);
                    }

                    return summaryClient
                        ?? throw new InvalidOperationException(
                            "The summary client could not be created.");
                },
                CompactionReasoning());
            var conversation = await PrepareSideConversationAsync(
                sideBase,
                turn.Prior,
                turn.Question,
                compactor,
                cancellationToken);
            if (conversation is null)
            {
                _sideQuestions.Fail(turn, SideQuestion.TooLarge);
                return;
            }

            var prepared = await _hooks.PrepareModelAsync(
                PluginModelPurpose.Side,
                conversation,
                ImageMediaTypes(),
                false,
                cancellationToken);
            var request = new ChatRequest(AttachmentMarkerText.ForTextModel(prepared), [], reasoning);
            var response = await _sideQuestions.StreamAsync(turn, client, request);
            if (response is not null)
            {
                await ReportModelResponseAsync(PluginModelPurpose.Side, response, cancellationToken);
                _sideQuestions.Complete(turn, response);
            }
        }
        catch (OperationCanceledException)
        {
            _sideQuestions.Fail(turn, SideQuestion.Cancelled);
        }
        catch (Exception exception)
        {
            _sideQuestions.Fail(
                turn,
                string.IsNullOrWhiteSpace(exception.Message)
                    ? "Side question failed."
                    : exception.Message);
        }
        finally
        {
            if (ownedSummary)
            {
                DisposeClient(summaryClient);
            }

            if (owned)
            {
                DisposeClient(client);
            }
        }
    }

    private sealed class SlashOutput(CodingSession session) : ISlashOutput
    {
        public void WriteNote(string text)
        {
            session.Note(text);
        }

        public void WriteError(string text)
        {
            session.Error(text);
        }

        public void WriteDocument(TranscriptDocument document)
        {
            session.Publish(new DocumentWritten(document));
        }
    }

    private static bool StopsBusyTurn(string input) =>
        SessionCommand.TryParse(input, out var command)
        && (StopsBusyTurn(command.Verb) || StopsPursuit(command));

    private static bool StopsPursuit(SessionCommand command) =>
        command.Verb == SessionVerb.Pursue
        && PursueArguments.TryParse(command.Argument, out var request, out _)
        && request.Action is PursueArguments.Action.Pause or PursueArguments.Action.Clear;

    private static bool StopsBusyTurn(SessionVerb verb) =>
        verb is SessionVerb.Quit
            or SessionVerb.Clear
            or SessionVerb.Resume
            or SessionVerb.Fork;
}
