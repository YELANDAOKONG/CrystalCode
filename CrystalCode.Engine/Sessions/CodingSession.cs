using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Crystal;
using Crystal.Agents;
using Crystal.Chat;
using Crystal.Harness;
using Crystal.Multimodal.Agents;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Harness;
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
using CrystalCode.Engine.Files;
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
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Images;
using CrystalCode.Engine.Tools.Questions.Interfaces;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Engine.Tools.Resources;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Commands;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Models;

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
    private readonly HashSet<string> _agentNotes = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _approvalQueue = new(1, 1);
    private readonly SemaphoreSlim _operatorGate = new(1, 1);
    private readonly AsyncLocal<string?> _childOrigin = new();
    private readonly AsyncLocal<string?> _childRequestId = new();
    private readonly AsyncLocal<bool> _insideApprovalPolicy = new();
    private readonly AsyncLocal<string?> _requestOrigin = new();
    private readonly AsyncLocal<Action<SessionEvent>?> _childPublish = new();
    private readonly AsyncLocal<Func<IReadOnlyList<ChatItem>>?> _childConversation = new();
    private readonly object _childGate = new();
    private readonly HashSet<string> _runningChildren = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ChildClients> _childClients = new(StringComparer.Ordinal);
    private readonly object _eventGate = new();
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
    private TokenUsage? _childTurnUsage;
    private bool _childUsageComplete = true;
    private TokenUsage? _parentTurnUsage;
    private readonly Dictionary<string, TokenUsage?> _childLiveUsage = new(StringComparer.Ordinal);
    private int _childModelCalls;
    private int _childToolCalls;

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

    private void AgentNote(string text)
    {
        lock (_childGate)
        {
            if (!_agentNotes.Add(text))
            {
                return;
            }
        }
        Note(text);
    }

    private IEnumerable<AgentDefinition> AvailableAgents(bool? planMode = null)
    {
        var catalog = AgentCatalog.Load(_home, _workspace.Root, _settings.Agents);
        foreach (var note in catalog.Notes)
        {
            AgentNote(note);
        }
        var plan = planMode ?? (_turnActive ? EffectiveChildPlanMode : _planMode);
        var planNames = plan
            ? WorkspaceCatalog.CreatePlan(_workspace, new TodoList(), _questions, _plugins, _skills, _external,
                _loadedPlugins, CreateImageDescriber(), _settings.DisabledBuiltInTools.For(true),
                McpPlanTools(), CreateResourceDescribers()).Definitions.Select(tool => tool.Name)
                .Append("view_image").ToHashSet(StringComparer.Ordinal)
            : null;
        foreach (var definition in catalog.Definitions)
        {
            if (plan && (definition.Name == "work" || definition.ManifestPath is not null && definition.Tools?.Any(name =>
                !planNames!.Contains(name)) == true))
            {
                continue;
            }
            HarnessSettings selected;
            try
            {
                selected = ResolveAgentModel(definition.Model);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
            {
                AgentNote($"Agent '{definition.Name}' unavailable: {exception.Message}");
                continue;
            }
            if (!_credentials.TryResolve(selected.ActiveProvider, out _, out var error))
            {
                AgentNote($"Agent '{definition.Name}' unavailable: {error}");
                continue;
            }
            yield return definition;
        }
    }

    private HarnessSettings ResolveAgentModel(AgentModelSettings model)
    {
        if (model.Provider is null && model.Model is null)
        {
            if (model.Thinking is not null || model.Context is not null || model.Tier is not null || model.Speed is not null)
            {
                AgentNote("Agent model options ignored while inheriting the parent model.");
            }
            return _settings.WithThinkingEffort(_thinkingEffort);
        }
        if (string.IsNullOrWhiteSpace(model.Provider) || string.IsNullOrWhiteSpace(model.Model))
        {
            throw new ArgumentException("Agent provider and model must be specified together.", nameof(model));
        }
        // An Agent with its own model is configured on its own: unset tier and
        // speed are not sent, and unset context is the model's first budget,
        // whatever the session chose for the same model.
        var provider = new ProviderName(model.Provider);
        var selected = _settings.WithSelection(provider, model.Model)
            .WithThinkingEffort(ThinkingSelection.Default)
            .WithTier(provider, model.Model, null)
            .WithSpeed(provider, model.Model, null);
        selected = selected.WithContextWindow(provider, model.Model, selected.ActiveModel.ContextWindows[0]);
        if (model.Thinking is string thinking)
        {
            try
            {
                var gear = ThinkingSelection.Parse(thinking);
                if (gear == ThinkingSelection.Default || gear == ThinkingSelection.Off && selected.ActiveModel.ThinkingCanDisable
                    || selected.ActiveModel.Thinking && selected.ActiveModel.AllowsEffort(gear.Value))
                {
                    selected = selected.WithThinkingEffort(gear);
                }
                else
                {
                    AgentNote($"Agent thinking '{thinking}' is unavailable; using the model default.");
                }
            }
            catch (ArgumentException)
            {
                AgentNote("Invalid Agent thinking gear ignored; using the model default.");
            }
        }
        if (model.Context is int context)
        {
            if (selected.ActiveModel.ContextWindows.Contains(context))
            {
                selected = selected.WithContextWindow(selected.Provider, selected.Model, context);
            }
            else
            {
                AgentNote("Unavailable Agent context window ignored.");
            }
        }
        if (model.Tier is string tier)
        {
            if (selected.ActiveModel.ServiceTiers.Contains(tier))
            {
                selected = selected.WithTier(selected.Provider, selected.Model, tier);
            }
            else
            {
                AgentNote("Unavailable Agent service tier ignored.");
            }
        }
        if (model.Speed is string speed)
        {
            if (selected.ActiveModel.Speeds.Contains(speed))
            {
                selected = selected.WithSpeed(selected.Provider, selected.Model, speed);
            }
            else
            {
                AgentNote("Unavailable Agent speed ignored.");
            }
        }
        return selected;
    }

    private static AgentModelSettings AgentSnapshot(HarnessSettings model) => new()
    {
        Provider = model.Provider.Value, Model = model.Model, Thinking = model.ThinkingEffort.Value,
        Context = model.ContextWindow, Tier = model.ServiceTier, Speed = model.Speed
    };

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
            _loadedPlugins, CreateImageDescriber(), _settings.DisabledBuiltInTools.For(true),
            McpPlanTools(), CreateResourceDescribers())
        : WorkspaceCatalog.CreateWork(_workspace, todos, _questions, _plugins, _skills, _external,
            _settings.BashTimeoutSeconds, _loadedPlugins, CreateImageDescriber(),
            disabledBuiltInTools: _settings.DisabledBuiltInTools.For(false),
            mcpTools: McpWorkTools(), describers: CreateResourceDescribers());

    private IReadOnlyList<Crystal.Multimodal.Tools.IMultimodalTool> ChildImageTools(TodoList todos)
    {
        var catalog = EffectiveChildPlanMode ? HostToolCatalog.Plan : HostToolCatalog.Work;
        var tools = _plugins.CreateMultimodalTools(_workspace, todos, _questions, catalog).ToList();
        tools.AddRange(EffectiveChildPlanMode
            ? _mcp.PlanMultimodalTools
            : _mcp.WorkMultimodalTools);
        tools.AddRange(EffectiveChildPlanMode ? _loadedPlugins.PlanMultimodalTools : _loadedPlugins.WorkMultimodalTools);
        tools.AddRange(EffectiveChildPlanMode ? _external.PlanMultimodalTools : _external.WorkMultimodalTools);
        tools.AddRange(ViewImageTool.ForSession(_workspace, sessionAcceptsImages: true));
        var replaced = _loadedPlugins.Replacements.Apply(
            tools,
            EffectiveChildPlanMode ? HostToolCatalog.Plan : HostToolCatalog.Work);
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
                var selected = ResolveAgentModel(definition.Model);
                var tools = catalog.Definitions.Select(tool => tool.Name)
                    .Concat(selected.ActiveModel.ImageInput ? ChildImageTools(todos).Select(tool => tool.Definition.Name) : [])
                    .Where(name => ChildToolAllowed(name) && (definition.Tools is null || definition.Tools.Contains(name)))
                    .Distinct(StringComparer.Ordinal).ToArray();
                child = new ChildSessionDocument
                {
                    Id = SessionStore.NewId(), Agent = agent, Label = label, Model = AgentSnapshot(selected) with { Compaction = definition.Model.Compaction },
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
        TokenUsage? settledUsage = null;
        todos.Replace(SessionMapper.ReadTodos(child.Todos));
        TurnResult? result = null;
        var archive = TranscriptCodec.Read(child.Archive.ToList());
        var notes = child.Notes.ToList();
        var images = new Dictionary<int, ImageAttachment>(_sessionStore.ReadImages(child.Images));
        var extraUsage = new UsageAccumulator();
        var extraModelCalls = 0;
        var modelCallsBaseline = child.ModelCalls;
        var toolCallsBaseline = child.ToolCalls;
        var runModelCalls = 0;
        var runToolCalls = 0;
        var latestUsage = SessionMapper.ReadUsage(child.Usage);
        var usageAfterCompaction = latestUsage;
        void UpdateCallCounts(int modelCalls, int toolCalls)
        {
            runModelCalls = modelCalls;
            runToolCalls = toolCalls;
            child = child with
            {
                ModelCalls = checked(modelCallsBaseline + runModelCalls + extraModelCalls),
                ToolCalls = checked(toolCallsBaseline + runToolCalls)
            };
            _children.Set(child);
            Publish(new ChildSessionChanged(child, invocation));
        }
        void Emit(SessionEvent value)
        {
            if (value is ContextEstimated estimate)
            {
                notes.Add($"Estimated context: ~{estimate.Tokens} tokens");
            }
            if (value is ErrorWritten error)
            {
                notes.Add(error.Text);
            }
            if (value is RetryScheduled retry)
            {
                notes.Add($"Retry {retry.Attempt.Attempt}: {retry.Attempt.Message}");
            }
            if (value is TodosChanged changed)
            {
                child = child with { Todos = SessionMapper.WriteTodos(changed.Items).ToArray() };
                _children.Set(child);
            }
            Publish(new ChildEventReceived(child.Id, invocation, value));
        }
        try
        {
            Publish(new ChildSessionChanged(child, invocation));
            await _childSlots.WaitAsync(cancellationToken);
            entered = true;
            _childOrigin.Value = $"{agent} / {child.Label} / {child.Id}";
            _childRequestId.Value = child.Id;
            _childPublish.Value = Emit;
            child = child with { Status = "running", PromptClock = child.PromptClock ?? DateTimeOffset.Now };
            _children.Set(child);
            Publish(new ChildSessionChanged(child, invocation));
            if (child.Model.Provider is null || child.Model.Model is null)
            {
                throw new InvalidDataException("The saved child model snapshot is incomplete; the parent model will not be substituted.");
            }
            var selectedModel = ResolveAgentModel(child.Model)
                .WithTier(new ProviderName(child.Model.Provider!), child.Model.Model!, child.Model.Tier)
                .WithSpeed(new ProviderName(child.Model.Provider!), child.Model.Model!, child.Model.Speed);
            var clients = GetChildClients(selectedModel);
            var items = TranscriptCodec.Read(child.Items.ToList());
            var directories = DirectoryAccessText.Render(_workspace.Access.Snapshot());
            var childPlan = EffectiveChildPlanMode || agent == "explore";
            var skills = child.Tools.Contains(SkillTool.ToolName) && _skills is not null
                ? CrystalCode.Engine.Skills.SkillGuidance.Render(_skills) : string.Empty;
            var facts = PromptContext.Create(_workspace.Root, selectedModel.Provider.Value, selectedModel.Model,
                childPlan ? "plan" : "work", skills, _prompts.Instructions,
                now: child.PromptClock,
                sessionId: child.Id,
                approval: _approval.Value,
                directories: directories,
                disabledTools: BuiltInToolSelection.Format(
                    _settings.DisabledBuiltInTools.For(childPlan)));
            var system = definition.ManifestPath is not null
                ? string.Empty
                : childPlan
                    ? _prompts.ComposeAgentPlan(facts, _placeholders)
                    : agent == "work"
                        ? _prompts.ComposeAgentWork(facts, _placeholders)
                        : _prompts.ComposeAgentGeneral(facts, _placeholders);
            system += "\n\n" + AgentPrompt.Rules + "\n\n" + PromptBinder.Apply(child.SystemPrompt, facts, _placeholders);
            // An overridden or manifest template may omit a slot the built-in templates declare. Add only what is missing.
            system = AppendMissing(system, facts.EnvironmentBlock);
            system = AppendMissing(system, facts.ClockBlock);
            system = AppendMissing(system, facts.ApprovalBlock);
            system += "\n\nParent mode: " + (EffectiveChildPlanMode ? "Plan. Inspect and report only." : "Work.");
            system = AppendMissing(system, _prompts.Instructions);
            system = AppendMissing(system, directories);
            system = AppendMissing(system, skills);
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
            child = child with { Items = TranscriptCodec.Write(items).ToArray(), Archive = TranscriptCodec.Write(archive).ToArray() };
            _children.Set(child);
            Publish(new ChildSessionChanged(child, invocation));
            var allowed = child.Tools.Where(ChildToolAllowed).ToHashSet(StringComparer.Ordinal);
            catalog = ChildCatalog(todos);
            var filtered = new ToolCatalog(catalog.Definitions.Where(tool => allowed.Contains(tool.Name))
                .Select(tool => catalog.Find(tool.Name)!));
            var executor = new CallScreeningExecutor(new ToolExecutor(filtered,
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1),
                _childPolicy, HarnessExceptionMapper.MapAsync));
            ContextAnchor? childAnchor = null;
            var observer = new ChildTurnObserver(Emit, (context, usage) =>
            {
                // A null context is a mid-stream update; keep the last finished figure.
                if (context is not null)
                {
                    latestUsage = context;
                    usageAfterCompaction = context;
                }
                UpdateChildUsage(invocation.ToString("N"), usage);
                Emit(new UsageChanged(latestUsage, usage is null ? null : SessionLedger.Add(SessionMapper.ReadUsage(child.CumulativeUsage), usage),
                    selectedModel.ContextWindow, true));
            }, _ => usageAfterCompaction = null,
                () => Emit(new TodosChanged(todos.Snapshot())),
                anchor => childAnchor = anchor,
                UpdateCallCounts);
            var limits = _settings.Agents.Limits.ToTurnLimits();
            IReadOnlyList<ChatItem> reviewItems = items;
            async Task<CompactionOutcome> CompactAsync(IReadOnlyList<ChatItem> context, CancellationToken token)
            {
                reviewItems = context;
                var compactionLimits = LimitsFor(selectedModel);
                if (!ContextAccountant.ShouldCompact(context, childAnchor, usageAfterCompaction, compactionLimits))
                {
                    return new CompactionOutcome(context, CompactionKind.Unchanged);
                }
                HarnessSettings summarySelection;
                if (child.Model.Compaction is { Provider: not null, Model: not null } ownCompaction)
                {
                    try
                    {
                        summarySelection = ResolveAgentModel(ownCompaction);
                    }
                    catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
                    {
                        Emit(new ErrorWritten("Agent compaction model unavailable: " + exception.Message));
                        return new CompactionOutcome(context, CompactionKind.Exhausted);
                    }

                    compactionLimits = LimitsFor(selectedModel, summarySelection);
                }
                else
                {
                    summarySelection = _settings.CompactionModel.Enabled
                        ? selectedModel.WithSelection(new ProviderName(_settings.CompactionModel.Provider!), _settings.CompactionModel.Model!)
                            .WithThinkingEffort(_settings.CompactionModel.ThinkingEffort)
                        : selectedModel;
                }
                var summaryClient = CreateClient(summarySelection.WithOutputTokenCap(compactionLimits.SummaryOutputCap()), auxiliary: true);
                try
                {
                    var budgeted = new ChildSummaryClient(summaryClient, _sharedBudget, () =>
                    {
                        extraModelCalls++;
                        UpdateCallCounts(runModelCalls, runToolCalls);
                    });
                    var compactor = new ContextCompactor(budgeted, _settings.Retry.ToOptions(),
                        attempt => Emit(new RetryScheduled(attempt)),
                        systemText: () => CompactionPrompt.ComposeSystem(facts.WithMode("compaction"),
                            _placeholders, _prompts.CompactionSystem),
                        reportResponse: (response, _) =>
                        {
                            extraUsage.Add(response.Usage);
                            return Task.CompletedTask;
                        },
                        userText: (conversation, todoText, prior) => CompactionPrompt.UserText(conversation, todoText, prior,
                            CurrentPromptBinding(facts.WithMode("compaction")), _prompts.CompactionUser),
                        reasoning: summarySelection.ThinkingEffort.ToReasoningOptions(summarySelection.ActiveModel),
                        requireDefaultStructure: () => CompactionPrompt.RequiresDefaultStructure(_prompts.CompactionUser));
                    var compacted = await compactor.CompactAsync(context, todos.Format(), compactionLimits, token);
                    if (!compacted.Compacted || TokenEstimator.Items(compacted.Transcript) >= TokenEstimator.Items(context))
                    {
                        return new CompactionOutcome(context, CompactionKind.Exhausted);
                    }
                    usageAfterCompaction = null;
                    childAnchor = null;
                    if (!string.IsNullOrWhiteSpace(compacted.Summary))
                    {
                        // The turn commits only new conversation items, so the
                        // child's record keeps the summary the same way the parent's does.
                        archive.Add(new ChatMessage(ChatRole.System, compacted.Summary));
                    }

                    Emit(new NoteWritten("Compacted child context"));
                    return compacted;
                }
                finally
                {
                    DisposeClient(summaryClient);
                }
            }
            _childConversation.Value = () => reviewItems;
            var reasoning = selectedModel.ThinkingEffort.ToReasoningOptions(selectedModel.ActiveModel);
            var purpose = EffectiveChildPlanMode ? CrystalCode.Plugins.Hooks.PluginModelPurpose.Plan : CrystalCode.Plugins.Hooks.PluginModelPurpose.Work;
            Task<IReadOnlyList<ChatItem>> PrepareAsync(IReadOnlyList<ChatItem> context, CancellationToken token) =>
                _hooks.PrepareModelAsync(purpose, context, images.ToDictionary(pair => pair.Key, pair => pair.Value.MimeType),
                    clients.Images is not null, token);
            Task ReportAsync(ChatResponse response, CancellationToken token) => _hooks.OnModelResponseAsync(purpose,
                response.Candidates[0].FinishReason, response.Candidates[0].Items, response.Usage,
                images.ToDictionary(pair => pair.Key, pair => pair.Value.MimeType), token).AsTask();
            if (clients.Images is not null)
            {
                var childTrimmer = new ResourceTrimmer();
                var imageExecutor = new PluginMultimodalExecutor(new HybridMultimodalToolExecutor(executor,
                    ChildImageTools(todos).Where(tool => allowed.Contains(tool.Definition.Name)), _childPolicy), _hooks);
                var adapter = new MultimodalChildAgent(clients.Images.Capabilities, async token =>
                {
                    var turn = new MultimodalStreamingTurn(clients.Images, imageExecutor, limits, images, observer,
                        reasoning, CompactAsync, _settings.Retry.ToOptions(), ReserveImageNumber,
                        image => { images.Add(image.Number, image); AddImage(image); },
                        () => new Dictionary<int, ImageAttachment>(images), archive.AddRange,
                        PrepareAsync, ReportAsync, _sharedBudget,
                        (context, held) => childTrimmer.Apply(context, held, selectedModel.EffectiveResourceTrim));
                    result = await turn.RunAsync(items, token);
                    return result;
                }, completed => MultimodalTranscript.Convert(completed.Transcript, images));
                var name = new MultimodalAgentName(agent);
                var harness = new MultimodalAgentHarness([new MultimodalAgentRegistration(name, adapter)])
                    .CreateSession(Guid.NewGuid(), new MultimodalHarnessLimits(0, null, null, null), cancellationToken);
                await harness.InvokeAsync(new MultimodalAgentInvocationRequest(invocation, name,
                    MultimodalTranscript.Convert(items, images), MultimodalAgentRunLimits.Unlimited), cancellationToken);
            }
            else
            {
                var permitted = new ChildToolExecutor(executor, allowed);
                var adapter = new ChildAgent(async (request, token) =>
                {
                    var turn = new StreamingTurn(clients.Text, new PluginToolExecutor(permitted, _hooks), limits,
                        observer, reasoning, CompactAsync, _settings.Retry.ToOptions(), archive.AddRange,
                        PrepareAsync, ReportAsync, _sharedBudget);
                    result = await turn.RunAsync(request.Items, token);
                    return result;
                });
                var harness = new AgentHarness([new AgentRegistration(new AgentName(agent), adapter)])
                    .CreateSession(Guid.NewGuid(), new HarnessLimits(0, null, null, null), cancellationToken);
                await harness.InvokeAsync(new AgentInvocationRequest(invocation, new AgentName(agent), items,
                    AgentRunLimits.Unlimited), cancellationToken);
            }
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
            notes.Add("Child execution failed.");
            Emit(new ErrorWritten(exception.Message));
            return JsonSerializer.Serialize(new { sessionId = child.Id, status = "failed", output = "Child execution failed; inspect its record." });
        }
        finally
        {
            if (result is not null)
            {
                var ledger = new SessionLedger();
                ledger.Restore(0, modelCallsBaseline, toolCallsBaseline, SessionMapper.ReadUsage(child.Usage),
                    SessionMapper.ReadUsage(child.CumulativeUsage));
                ledger.Record(result);
                if (extraModelCalls > 0)
                {
                    ledger.RecordChildUsage(extraModelCalls, 0, extraUsage.Build());
                }
                child = child with
                {
                    Items = TranscriptCodec.Write(result.Transcript).ToArray(),
                    Usage = SessionMapper.WriteUsage(latestUsage ?? result.Usage),
                    CumulativeUsage = SessionMapper.WriteUsage(ledger.CumulativeUsage),
                    ModelCalls = ledger.ModelCalls, ToolCalls = ledger.ToolCalls
                };
                lock (_usageGate)
                {
                    _childModelCalls += result.ModelCallCount + extraModelCalls;
                    _childToolCalls += result.ToolCallCount;
                    if (result.ModelCallCount > 0 && result.AccumulatedUsage is null
                        || extraModelCalls > 0 && extraUsage.Build() is null)
                    {
                        _childUsageComplete = false;
                    }
                    if (result.AccumulatedUsage is not null)
                    {
                        _childTurnUsage = SessionLedger.Add(_childTurnUsage, result.AccumulatedUsage);
                    }
                    if (extraUsage.Build() is { } summaryUsage)
                    {
                        _childTurnUsage = SessionLedger.Add(_childTurnUsage, summaryUsage);
                    }
                }
            }
            child = child with
            {
                Archive = TranscriptCodec.Write(archive).ToArray(), Notes = notes.ToArray(),
                Todos = SessionMapper.WriteTodos(todos.Snapshot()).ToArray(),
                Images = [.. SessionMapper.WriteImages(images.Values), .. child.Images.Where(image => !images.ContainsKey(image.Number))],
                Status = result?.StopReason.Value ?? (cancellationToken.IsCancellationRequested ? "interrupted" : "failed"),
                StopReason = result?.StopReason.Value
            };
            lock (_childGate)
            {
                _children.Set(child);
                if (result is not null)
                {
                    var reported = result.AccumulatedUsage;
                    if (extraModelCalls > 0)
                    {
                        reported = reported is not null && extraUsage.Build() is { } extra
                            ? SessionLedger.Add(reported, extra) : null;
                    }
                    settledUsage = reported;
                    lock (_usageGate)
                    {
                        _ledger.RecordChildUsage(result.ModelCallCount + extraModelCalls, result.ToolCallCount, reported);
                    }
                }
                _runningChildren.Remove(child.Id);
            }
            try
            {
                if (result is not null)
                {
                    UpdateChildUsage(invocation.ToString("N"), settledUsage);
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

    private IReadOnlyList<ChatItem> CheckpointItems(IEnumerable<ChatItem> source)
    {
        var items = source.ToList();
        var completed = items.OfType<ToolResult>().Select(result => result.CallId).ToHashSet(StringComparer.Ordinal);
        var children = _children.Snapshot();
        foreach (var call in items.OfType<ToolCall>().ToArray())
        {
            if (completed.Contains(call.CallId))
            {
                continue;
            }
            var child = call.Name == TaskTool.ToolName ? children.LastOrDefault(value => value.ParentCallId == call.CallId) : null;
            var output = child is null
                ? "Tool execution did not complete before this checkpoint. Inspect existing effects before retrying."
                : JsonSerializer.Serialize(new
                {
                    sessionId = child.Id, status = child.Status,
                    output = child.Status == "completed"
                        ? TranscriptCodec.Read(child.Archive.ToList()).OfType<ChatMessage>()
                            .LastOrDefault(message => message.Role == ChatRole.Assistant)?.Text
                        : "The child did not finish before this checkpoint. Inspect it and continue using sessionId; do not duplicate its work."
                });
            items.Add(new ToolResult(call.CallId, output, child?.Status == "completed" ? ToolResultStatus.Success : ToolResultStatus.Failure));
        }
        return items;
    }

    private TokenUsage? LiveCumulativeUsage()
    {
        var cumulative = _turnCumulativeBaseline;
        if (_parentTurnUsage is not null)
        {
            cumulative = SessionLedger.Add(cumulative, _parentTurnUsage);
        }
        foreach (var usage in _childLiveUsage.Values)
        {
            if (usage is null)
            {
                return null;
            }
            cumulative = SessionLedger.Add(cumulative, usage);
        }
        return cumulative;
    }

    private void UpdateChildUsage(string id, TokenUsage? usage)
    {
        TokenUsage? cumulative;
        TokenUsage? context;
        lock (_usageGate)
        {
            _childLiveUsage[id] = usage;
            cumulative = LiveCumulativeUsage();
            context = _shownUsage;
        }
        ShowUsage(context, cumulative, interim: true);
    }

    private void ReleaseChildClients()
    {
        lock (_childGate)
        {
            foreach (var clients in _childClients.Values)
            {
                DisposeClient(clients.Text);
                DisposeClient(clients.Images);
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
                    var selected = ResolveAgentModel(definition.Model);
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

    private void ChangeAgents(string argument)
    {
        try
        {
            ChangeAgentsCore(argument);
            PublishOptions();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException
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
                ["Concurrency", _settings.Agents.MaxConcurrent.ToString(System.Globalization.CultureInfo.InvariantCulture)]
            ], [], 0)
        };
        if (catalog.Definitions.Count > 0)
        {
            var rows = catalog.Definitions
                .Select(agent => (IReadOnlyList<string>)
                [
                    agent.Name,
                    (agent.Model.Provider is null || agent.Model.Model is null
                        ? "Inherit"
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
                resolved = ResolveAgentModel(next);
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
            var manifest = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
                ?? throw new InvalidDataException("Agent manifest is invalid.");
            if (next is null)
            {
                manifest.Remove("compaction");
            }
            else
            {
                manifest["compaction"] = JsonSerializer.SerializeToNode(next, HomeJson.Options);
            }

            AtomicFile.WriteText(path, manifest.ToJsonString(HomeJson.Options), ownerOnly: false);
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
        if (_turnActive || _compacting)
        {
            Error("Agent settings cannot change during a turn or compaction.");
            return;
        }
        var settings = _settings.Agents;
        if (parts.Count == 1 && parts[0] is "on" or "off")
        {
            settings = settings with { Enabled = parts[0] == "on" };
            SaveSettings(current => current.WithAgents(current.Agents with { Enabled = settings.Enabled }));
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
            var resolved = ResolveAgentModel(model);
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
                var manifest = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
                    ?? throw new InvalidDataException("Agent manifest is invalid.");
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
                AtomicFile.WriteText(path, manifest.ToJsonString(HomeJson.Options), ownerOnly: false);
            }
            else
            {
                SaveSettings(current => current.WithAgents(current.Agents.WithModel(definition.Name, model)));
            }
        }
        else
        {
            Error("Use /agents [on|off|concurrency <1-8>|limit <model-calls|tool-calls|duration> [value]|model <name> [provider model]|thinking|context|tier|speed <name> [value]|compaction <name> model|thinking|context|tier|speed|clear [value]].");
            return;
        }
        RebuildExecutors();
        RefreshChrome();
        RefreshSlashCommands();
        Note("Agent settings updated.");
    }

    private IStreamingChatClient _client;
    private IStreamingChatClient? _approvalClient;
    private string? _approvalClientKey;
    private IStreamingChatClient? _extendedClient;
    private string? _extendedClientKey;
    private IStreamingChatClient? _compactionClient;
    private string? _compactionClientKey;
    private IStreamingMultimodalChatClient? _multimodalClient;
    private readonly Dictionary<ResourceKind, IStreamingMultimodalChatClient> _descriptionClients = [];
    private HarnessSettings _settings;

    // Disk snapshot plus operator edits. Launch overrides stay on _settings
    // unless the operator changes that field. Provider and model from the
    // command line are already on this copy.
    private HarnessSettings _persisted;
    private readonly ISettingsStore _settingsStore;
    private readonly CredentialStore _credentials;
    private readonly PromptStore _promptStore;
    private readonly SessionStore _sessionStore;
    private readonly PromptHistoryStore _promptHistoryStore;
    private ContextCompactor _compactor;
    private readonly PluginRegistry _plugins;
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
    private SessionCacheUsage? _publishedCacheUsage;
    private readonly SessionReviewContext _reviewContext = new();
    private readonly SessionLedger _ledger = new();
    private ChildSessionStore _children = new();
    private readonly TodoList _todos = new();
    private readonly MessageQueue _queue = new();
    private Task _promptHistoryTail = Task.CompletedTask;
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
    // Settings chosen while a turn or compaction runs; ApplyPendingSettings
    // applies them once that work is collected.
    private ModelSelection? _pendingModel;
    private int? _pendingContext;
    private bool _pendingTierSet;
    private string? _pendingTier;
    private bool _pendingSpeedSet;
    private string? _pendingSpeed;
    private ThinkingSelection? _pendingThinking;
    private string? _pendingMode;
    private ApprovalMode? _pendingApproval;
    private ThinkingSelection? _pendingApprovalThinking;
    private ThinkingSelection? _pendingExtendedApprovalThinking;
    private ReviewRiskLevel? _pendingExtendedApprovalTrigger;
    private bool? _pendingExtendedApprovalPrimary;
    private readonly AsyncLocal<SessionInputCapture?> _inputCapture = new();
    private List<ChatItem> _transcript;
    private readonly object _archiveGate = new();
    private List<ChatItem> _archive = [];
    private Dictionary<int, ImageAttachment> _images = [];
    private readonly ResourceTrimmer _resourceTrimmer = new();
    private readonly object _imagesGate = new();
    private List<SessionImageDocument> _unavailableImages = [];
    private readonly List<(int Number, string? Origin)> _pendingImages = [];
    private readonly Dictionary<int, string?> _draftImages = [];
    private int _nextImageNumber = 1;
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
    private readonly object _recallGate = new();
    private bool _recallOpen;
    private bool _recallPending;
    private bool _recallSpoiled;
    private string? _recallText;
    private string? _recallOrigin;
    private int _recallBaseline;
    private readonly object _topicGate = new();
    private string? _topic;
    private bool _topicByOperator;
    private bool _topicAttempted;
    private CancellationTokenSource? _topicSource;
    private Task? _topicTask;
    private long _topicGeneration;
    private readonly object _sideGate = new();
    private readonly List<SideExchange> _sideExchanges = [];
    private CancellationTokenSource? _sideSource;
    private Task? _sideTask;
    private long _sideGeneration;
    private bool _sideRunning;
    private string? _sidePending;
    private string _sideLive = string.Empty;
    private string? _sideFailure;
    private bool _sideThinking;
    private TokenUsage? _shownUsage;
    private TokenUsage? _shownCumulative;
    private TokenUsage? _turnCumulativeBaseline;
    private bool _promptHistoryAvailable = true;
    private bool _checkpointFailed;

    private CodingSession(
        HarnessSettings settings,
        ISettingsStore settingsStore,
        CredentialStore credentials,
        CrystalHome home,
        Workspace workspace,
        SessionFrontEnd frontEnd,
        PluginRegistry plugins,
        SessionDocument? resume,
        HarnessSettings? persistedSettings,
        IReadOnlyList<DirectoryAccess>? launchAccess,
        IReadOnlyList<DirectoryAccess>? additionalRoots,
        bool forked,
        SessionLock sessionLock)
    {
        ArgumentNullException.ThrowIfNull(frontEnd);
        ArgumentNullException.ThrowIfNull(frontEnd.Trust);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(credentials);
        _settings = settings;
        _persisted = persistedSettings ?? settings;
        _settingsStore = settingsStore;
        _credentials = credentials;
        _promptStore = new PromptStore(home);
        _sessionStore = new SessionStore(home, settings.SessionStorage);
        _promptHistoryStore = new PromptHistoryStore(home, workspace.Root);
        _workspace = workspace;
        _formatter = new FileFormatter(workspace, () => _settings.Formatter, Note);
        workspace.Formatter = _formatter;
        _plugins = plugins;
        _frontEnd = frontEnd;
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
            settings.BackgroundBashTimeoutSeconds);
        _thinkingEffort = settings.ThinkingEffort;
        _grants = new GrantStore(home);
        _trust = new WorkspaceTrustStore(home);
        _home = home;
        _fileRequests = new MultimodalFileRequests(home.Root);
        _providerUsage = new ProviderUsageLedger(sessionLock.Id);
        _modes = ModeCatalog.Load(home, _workspace.Root);
        _skillDiscovery = SkillDiscovery.Create(home);
        _modelView = new PluginModelView(CurrentPluginModel, CurrentPluginReview);
        _clientView = new PluginClientView(
            () => _settings.ApprovalModel.Enabled,
            CreateSideSessionClient,
            CreateSideImageClient,
            CreateSideReviewClient);
        ApplyPlugins(PluginCatalog.Load(_home, _workspace, _settings.Plugins, _toolHost));
        _client = CreateClient(settings);
        _multimodalClient = CreateMultimodalClient(settings);
        BindCompactor();
        _promptResolution = ResolvePrompts();
        _prompts = _promptResolution.Prompts;
        ReloadSkills();
        _sessionId = sessionLock.Id;
        _sessionLock = sessionLock;
        _sessionCreatedUtc = DateTimeOffset.UtcNow;
        _transcript = [new ChatMessage(ChatRole.System, CurrentSystemText())];
        _replayOnStart = resume is not null;
        if (resume is not null)
        {
            ApplyDocument(resume);
        }
        else
        {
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
        bool forked = false)
    {
        if (resume is not null && !DirectoryAccessPolicy.TryValidateSaved(resume.Access, out var error))
        {
            throw new ArgumentException(error, nameof(resume));
        }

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
                resume,
                persistedSettings,
                launchAccess,
                additionalRoots,
                forked,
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
            var open = current;
            if (!current && _sessionStore.TryLock(summary.Id, out var probe))
            {
                probe.Dispose();
            }
            else
            {
                open = true;
            }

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
                summary.Topic));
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
    /// The option catalog front ends draw as settings: each value names the
    /// command that selects it. The same list <see cref="SessionOptionsChanged"/> carries.
    /// </summary>
    public IReadOnlyList<SessionOption> ListOptions() =>
        SessionOptionCatalog.Build(
            _settings,
            CurrentModeName(),
            [.. _modes.Definitions.Select(static mode => (mode.Name, mode.Description))],
            _thinkingEffort,
            _approval,
            _promptResolution.PromptSet,
            [PromptSetNames.Default, .. _promptResolution.AvailableSets.Where(static name => name != PromptSetNames.Default)]);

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
        await LoadPromptHistoryAsync(cancellationToken);
        PublishPreferences();
        RefreshSlashCommands();
        Publish(new SessionStarted(CurrentChrome()));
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
        if (!string.IsNullOrWhiteSpace(CurrentPromptStatus()))
        {
            Note("Prompt set  " + _promptResolution.PromptSet);
        }

        var attachmentStatus = PromptAttachmentText.Status(_promptResolution);
        if (attachmentStatus.Length > 0)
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

        if (PrepareSubmittedDraft(input))
        {
            await StartTurnAsync(input, cancellationToken);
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
            QueueFollowUp(text, quickPrompt: true);
            return;
        }

        await StartTurnAsync(text, cancellationToken, attachPendingImages: false);
    }

    private async Task HandleQuickAsync(string argument, bool queueOnly, CancellationToken cancellationToken)
    {
        CloseRecallWindow();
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
    public IDisposable BeginOrigin(string? origin)
    {
        var previous = _requestOrigin.Value;
        _requestOrigin.Value = string.IsNullOrWhiteSpace(origin) ? null : origin;
        return new OriginScope(this, previous);
    }

    /// <summary>The origin of the current async flow, or null.</summary>
    public string? CurrentOrigin => _requestOrigin.Value;

    private sealed class OriginScope(CodingSession session, string? previous) : IDisposable
    {
        public void Dispose() => session._requestOrigin.Value = previous;
    }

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
    public bool RecallPending
    {
        get
        {
            lock (_recallGate)
            {
                return _recallPending;
            }
        }
    }

    /// <summary>
    /// Cancels a turn that has not shown model output and, when the turn is
    /// collected, removes that user message. Returns false when the message
    /// must stay: the model has already produced output, a follow-up is
    /// queued, or a trusted image marker can no longer be held.
    /// </summary>
    public bool TryRecall()
    {
        CancellationTokenSource? source;
        lock (_recallGate)
        {
            if (!_recallOpen
                || _recallText is null
                || !_turnActive
                || _turnSource is null
                || _queue.Count > 0
                || !HeldImagesCover(_recallText))
            {
                return false;
            }

            source = _turnSource;
            _recallOpen = false;
            _recallPending = true;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // FinishTurn already took the source. Leave a pending recall for
            // it to collect. Returning false here would clear the composer
            // or count as an exit press.
            lock (_recallGate)
            {
                if (_recallText is null)
                {
                    _recallPending = false;
                }
            }

            return true;
        }

        return true;
    }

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
        var removed = _queue.RetractLast();
        text = removed?.Text ?? string.Empty;
        origin = removed?.Origin;
        if (removed is null)
        {
            return false;
        }

        ShowQueue();
        return true;
    }

    private void OpenRecallWindow(string message)
    {
        lock (_recallGate)
        {
            _recallText = message;
            _recallOrigin = CurrentOrigin;
            _recallBaseline = _transcript.Count;
            _recallOpen = true;
            _recallPending = false;
            _recallSpoiled = false;
        }
    }

    /// <summary>
    /// Closes the recall window. A recall already accepted is dropped when
    /// output arrives before the turn is collected.
    /// </summary>
    private void CloseRecallWindow()
    {
        lock (_recallGate)
        {
            _recallOpen = false;
            if (_recallPending)
            {
                _recallSpoiled = true;
            }
        }
    }

    private string? AcceptedRecall()
    {
        lock (_recallGate)
        {
            var text = _recallPending && !_recallSpoiled ? _recallText : null;
            _recallPending = false;
            _recallOpen = false;
            _recallSpoiled = false;
            _recallText = null;
            return text;
        }
    }

    private void PublishRecallIfStripped()
    {
        var recalled = AcceptedRecall();
        if (recalled is null || !TryStripRecalledMessage(recalled))
        {
            return;
        }

        // The message returns to the composer of the client that sent it.
        Publish(new UserMessageRecalled(recalled) { Origin = _recallOrigin });
    }

    private bool TryStripRecalledMessage(string text)
    {
        if (_transcript.Count != _recallBaseline
            || _transcript.Count == 0
            || _transcript[^1] is not ChatMessage message
            || message.Role != ChatRole.User
            || !string.Equals(message.Text, text, StringComparison.Ordinal)
            || !TryImageNumbers(text, out var numbers))
        {
            return false;
        }

        lock (_archiveGate)
        {
            if (_archive.Count == 0
                || _archive[^1] is not ChatMessage archived
                || archived.Role != ChatRole.User
                || !string.Equals(archived.Text, text, StringComparison.Ordinal))
            {
                return false;
            }

            _archive.RemoveAt(_archive.Count - 1);
        }

        _transcript.RemoveAt(_transcript.Count - 1);
        foreach (var number in numbers)
        {
            _draftImages[number] = _recallOrigin;
        }

        return true;
    }

    private bool HeldImagesCover(string text) =>
        TryImageNumbers(text, out _);

    private bool TryImageNumbers(string text, out List<int> numbers)
    {
        numbers = [];
        var images = ImageSnapshot();
        foreach (Match match in ImageMarkerText.Matches(text))
        {
            if (!int.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number)
                || !images.ContainsKey(number))
            {
                return false;
            }

            if (!numbers.Contains(number))
            {
                numbers.Add(number);
            }
        }

        return true;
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

    private bool SettingsBusy => _turnActive || _compacting;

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

    private SessionPendingSettings CurrentPending() =>
        new(
            _pendingModel?.Provider.Value,
            _pendingModel?.Model,
            _pendingContext,
            _pendingTierSet ? _pendingTier ?? SessionPendingSettings.Unset : null,
            _pendingSpeedSet ? _pendingSpeed ?? SessionPendingSettings.Unset : null,
            _pendingThinking?.Value,
            _pendingMode,
            _pendingApproval?.Value,
            _pendingApprovalThinking?.Value,
            _pendingExtendedApprovalThinking?.Value,
            _pendingExtendedApprovalTrigger?.Value,
            _pendingExtendedApprovalPrimary);

    /// <summary>
    /// Applies the settings chosen during the turn or compaction that just
    /// ended, in a fixed order. A value that no longer applies writes an error
    /// and the rest still apply. The errors belong to no submitted input.
    /// </summary>
    private void ApplyPendingSettings()
    {
        if (SettingsBusy || CurrentPending().IsEmpty)
        {
            return;
        }

        var model = _pendingModel;
        var context = _pendingContext;
        var tierSet = _pendingTierSet;
        var tier = _pendingTier;
        var speedSet = _pendingSpeedSet;
        var speed = _pendingSpeed;
        var thinking = _pendingThinking;
        var mode = _pendingMode;
        var approval = _pendingApproval;
        var approvalThinking = _pendingApprovalThinking;
        var extendedThinking = _pendingExtendedApprovalThinking;
        var extendedTrigger = _pendingExtendedApprovalTrigger;
        var extendedPrimary = _pendingExtendedApprovalPrimary;
        _pendingModel = null;
        ClearPendingModelSlots();
        _pendingThinking = null;
        _pendingMode = null;
        _pendingApproval = null;
        _pendingApprovalThinking = null;
        _pendingExtendedApprovalThinking = null;
        _pendingExtendedApprovalTrigger = null;
        _pendingExtendedApprovalPrimary = null;

        // The values were chosen earlier, perhaps by another client, so what
        // applying them writes goes to everyone and fails no current request.
        var capture = _inputCapture.Value;
        _inputCapture.Value = null;
        using var origin = BeginOrigin(null);
        try
        {
            if (model is not null)
            {
                ChangeModel(model.Provider.Value + " " + model.Model);
            }

            if (context is int window)
            {
                ChangeContext(window.ToString(System.Globalization.CultureInfo.InvariantCulture));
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
                if (TrySetMode(mode, out var modeError))
                {
                    Note("Mode  " + ModeLabel.For(_planMode, _customMode));
                }
                else
                {
                    Error(modeError);
                }
            }

            if (approval is not null)
            {
                ChangeApproval(approval.Value);
            }

            if (approvalThinking is not null)
            {
                ChangeReviewerThinking(extended: false, approvalThinking.Value);
            }

            if (extendedThinking is not null)
            {
                ChangeReviewerThinking(extended: true, extendedThinking.Value);
            }

            if (extendedTrigger is not null)
            {
                ChangeExtendedApprovalTrigger(extendedTrigger);
            }

            if (extendedPrimary is bool include)
            {
                ChangeExtendedApprovalPrimary(include);
            }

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
        var busy = SettingsBusy;
        if (!busy)
        {
            ReloadModes(announce: true);
        }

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

        if (!TrySetMode(requested, out var error))
        {
            Error(error);
        }
        else if (!busy)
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

    private void SaveSettings(Func<HarnessSettings, HarnessSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        _settings = change(_settings);
        _persisted = change(_persisted);
        _settingsStore.Save(_persisted);
    }

    /// <summary>
    /// Reports the current unsent draft so attachments the operator deleted
    /// are discarded. Ignored while a turn runs.
    /// </summary>
    public void NotifyDraftChanged(string draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!_turnActive)
        {
            PruneDraftImages(draft);
        }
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
        CancelAndClearSide(announce: false);
        CancelTopic();
        try
        {
            PruneDraftImages(string.Empty, includeQueue: false, allOrigins: true);
            if (HasConversation())
            {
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

    private async Task LoadPromptHistoryAsync(CancellationToken cancellationToken)
    {
        try
        {
            Publish(new PromptHistoryLoaded(await _promptHistoryStore.LoadAsync(cancellationToken)));
        }
        catch (IOException)
        {
            _promptHistoryAvailable = false;
            Note("Prompt history is unavailable");
        }
        catch (UnauthorizedAccessException)
        {
            _promptHistoryAvailable = false;
            Note("Prompt history is unavailable");
        }
    }

    private async Task SavePromptHistoryAsync(string text, CancellationToken cancellationToken)
    {
        if (!_promptHistoryAvailable)
        {
            return;
        }

        try
        {
            await _promptHistoryStore.AppendAsync(text, cancellationToken);
        }
        catch (IOException)
        {
            _promptHistoryAvailable = false;
            Note("Prompt history could not be saved");
        }
        catch (UnauthorizedAccessException)
        {
            _promptHistoryAvailable = false;
            Note("Prompt history could not be saved");
        }
    }

    private void RememberPrompt(string text)
    {
        if (!_promptHistoryAvailable || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var previous = _promptHistoryTail;
        _promptHistoryTail = RememberPromptAfterAsync(previous, text);
    }

    private async Task RememberPromptAfterAsync(Task previous, string text)
    {
        try
        {
            await previous;
        }
        catch (Exception)
        {
            // The earlier write already reported the failure.
        }

        await SavePromptHistoryAsync(text, CancellationToken.None);
    }

    private async Task FlushPromptHistoryAsync()
    {
        while (true)
        {
            var pending = _promptHistoryTail;
            try
            {
                await pending;
            }
            catch (Exception)
            {
                // SavePromptHistoryAsync already noted the failure.
            }

            if (ReferenceEquals(pending, _promptHistoryTail))
            {
                return;
            }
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
                if (CompactionModelArguments.IsModelCommand(parsed.Argument))
                {
                    if (!CompactionModelArguments.TryParse(
                            parsed.Argument,
                            out var request,
                            out var parseError))
                    {
                        Error(parseError);
                    }
                    else
                    {
                        ChangeCompactionModel(request);
                    }
                }
                else if (CompactionThinkingArguments.IsThinkingCommand(parsed.Argument))
                {
                    ChangeCompactionThinking(CompactionThinkingArguments.Parse(parsed.Argument));
                }
                else if (ApprovalSlotArguments.TryParse(parsed.Argument, out var compactionSlot))
                {
                    ChangeCompactionSlot(compactionSlot);
                }
                else if (CompactionSummaryArguments.IsSummaryCommand(parsed.Argument)
                    || CompactionSummaryArguments.IsAutomaticCommand(parsed.Argument))
                {
                    ChangeCompactionSummary(parsed.Argument);
                }
                else if (CompactionMicroArguments.IsMicroCommand(parsed.Argument))
                {
                    if (!CompactionMicroArguments.TryParse(
                            parsed.Argument,
                            out var enabled,
                            out var parseError))
                    {
                        Error(parseError);
                    }
                    else
                    {
                        ChangeMicroCompaction(enabled);
                    }
                }
                else
                {
                    Error("Compact accepts no argument, or full, model, thinking, tier, speed, context, summary, auto, and micro.");
                }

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

            ApplyPendingSettings();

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
                ChangeResourceTrim(command.Argument);
                return (true, false);
            case SessionVerb.Speed:
                ChangeCatalogSlot(command.Argument, serviceTier: false);
                return (true, false);
            case SessionVerb.Thinking:
                ChangeThinking(command.Argument);
                return (true, false);
            case SessionVerb.Tokens:
                ChangeEstimatedTokens(command.Argument);
                return (true, false);
            case SessionVerb.Verbose:
                ChangeVerbose(command.Argument);
                return (true, false);
            case SessionVerb.Model:
                ChangeModel(command.Argument);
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
                ChangeStatusLine(command.Argument);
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
                ChangeAccess(command.Argument);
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
                ChangeRules(command.Argument);
                return (true, false);
            case SessionVerb.Theme:
                await ChangeThemeAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Retry:
                await RetryFailedRequestAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Notify:
                await ChangeNotifyAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Formatters:
                ChangeFormatters(command.Argument);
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
                ChangeResourceModel(command.Argument);
                return (true, false);
            case SessionVerb.Topic:
                ChangeTopic(command.Argument);
                return (true, false);
            case SessionVerb.Title:
                ChangeTitle(command.Argument);
                return (true, false);
            case SessionVerb.Pursue:
                await ChangePursueAsync(command.Argument, cancellationToken);
                return (true, false);
            case SessionVerb.Todos:
                ChangeTodos(command.Argument);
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

    private const string AccessUsage =
        "Use /access, /access add <path> read|write, /access remove <path>, /access default, /access default add <path> read|write, or /access default remove <path>.";

    private void ChangeAccess(string argument)
    {
        var text = argument.Trim();
        if (text.Length == 0)
        {
            Note("Workspace  " + _workspace.Access.ModeFor(_workspace.Root, _workspace.Root) + "  " + _workspace.Root);
            foreach (var rule in _workspace.Access.Snapshot())
            {
                Note("Access  " + rule.Mode + "  " + rule.Path);
            }

            Note("Directory access applies to built-in file tools, not shell or extension process isolation.");
            return;
        }

        if (text.Equals("default", StringComparison.Ordinal)
            || text.StartsWith("default ", StringComparison.Ordinal))
        {
            var rest = text.Length == "default".Length
                ? string.Empty
                : text["default".Length..].Trim();
            ChangeDefaultAccess(rest);
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing directory access.");
            return;
        }

        if (text.StartsWith("add ", StringComparison.Ordinal))
        {
            if (!TrySplitAccessAdd(text, out var path, out var mode))
            {
                Error(AccessUsage);
                return;
            }

            if (!TrySetDirectoryAccess(path, mode, out var error))
            {
                Error(error);
                return;
            }

            Note("Access updated  " + mode + "  " + path);
            return;
        }

        if (text.StartsWith("remove ", StringComparison.Ordinal))
        {
            var path = UnquoteAccessPath(text[7..]);
            if (!_workspace.TryGetEntryPath(path, out var entryPath, out var error))
            {
                Error(error);
                return;
            }

            var removed = _workspace.Access.RemoveByEntryPath(Path.TrimEndingDirectorySeparator(entryPath));
            if (!removed)
            {
                if (!_workspace.TryGetFullPath(path, out var fullPath, out error))
                {
                    Error(error);
                    return;
                }

                removed = _workspace.Access.Remove(Path.TrimEndingDirectorySeparator(fullPath));
            }

            if (!removed)
            {
                Error("No session access rule for that directory.");
                return;
            }

            ReplaceLiveSystem();
            SaveSession();
            Note("Access removed  " + entryPath);
            return;
        }

        Error(AccessUsage);
    }

    private void ChangeDefaultAccess(string text)
    {
        var store = new WorkspaceAccessStore(_home);
        if (text.Length == 0)
        {
            if (!store.TryList(_workspace.Root, out var rules, out var listError))
            {
                Error(listError);
                return;
            }

            if (rules.Count == 0)
            {
                Note("No default directories for this workspace.");
                return;
            }

            foreach (var rule in rules)
            {
                Note("Default  " + rule.Mode + "  " + rule.Path);
            }

            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing directory access.");
            return;
        }

        if (text.StartsWith("add ", StringComparison.Ordinal))
        {
            if (!TrySplitAccessAdd(text, out var path, out var mode))
            {
                Error(AccessUsage);
                return;
            }

            if (!TryResolveDirectoryAccess(path, mode, out var rule, out var resolveError))
            {
                Error(resolveError);
                return;
            }

            if (!store.TrySet(_workspace.Root, rule, out var saveError))
            {
                Error(saveError);
                return;
            }

            if (!TrySetDirectoryAccess(path, mode, out var sessionError))
            {
                Error(sessionError);
                return;
            }

            Note("Default access updated  " + mode + "  " + path);
            return;
        }

        if (text.StartsWith("remove ", StringComparison.Ordinal))
        {
            var path = UnquoteAccessPath(text[7..]);
            if (!_workspace.TryGetEntryPath(path, out var entryPath, out var pathError))
            {
                Error(pathError);
                return;
            }

            entryPath = Path.TrimEndingDirectorySeparator(entryPath);
            string? canonical = null;
            if (_workspace.TryGetFullPath(path, out var fullPath, out _))
            {
                canonical = Path.TrimEndingDirectorySeparator(fullPath);
            }

            if (!store.TryRemove(_workspace.Root, entryPath, canonical, out var removed, out var removeError))
            {
                Error(removeError);
                return;
            }

            if (!removed)
            {
                Error("No default access rule for that directory.");
                return;
            }

            var sessionRemoved = _workspace.Access.RemoveByEntryPath(entryPath);
            if (!sessionRemoved && canonical is not null)
            {
                sessionRemoved = _workspace.Access.Remove(canonical);
            }

            if (sessionRemoved)
            {
                ReplaceLiveSystem();
                SaveSession();
            }

            Note("Default access removed  " + entryPath);
            return;
        }

        Error(AccessUsage);
    }

    private static bool TrySplitAccessAdd(string text, out string path, out string mode)
    {
        path = string.Empty;
        mode = string.Empty;
        var split = text.LastIndexOf(' ');
        if (split <= "add ".Length)
        {
            return false;
        }

        path = UnquoteAccessPath(text[4..split]);
        mode = text[(split + 1)..];
        return true;
    }

    private static string UnquoteAccessPath(string path)
    {
        var trimmed = path.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"'
            ? trimmed[1..^1]
            : trimmed;
    }

    private void ChangeApproval(string argument)
    {
        if (ExtendedApprovalArguments.IsExtendedCommand(argument))
        {
            if (!ExtendedApprovalArguments.TryParse(argument, out var extended, out var extendedError))
            {
                Error(extendedError);
                return;
            }

            ChangeExtendedApproval(extended);
            return;
        }

        if (ApprovalModelArguments.IsModelCommand(argument))
        {
            if (!ApprovalModelArguments.TryParse(argument, out var request, out var parseError))
            {
                Error(parseError);
                return;
            }

            ChangeReviewerModel(extended: false, request.Show, request.Enabled, request.Selection);
            return;
        }

        if (ApprovalThinkingArguments.IsThinkingCommand(argument))
        {
            ChangeReviewerThinking(extended: false, ApprovalThinkingArguments.Parse(argument).Effort);
            return;
        }

        if (ApprovalSlotArguments.TryParse(argument, out var slot))
        {
            ChangeReviewerSlot(extended: false, slot);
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

    private void ChangeExtendedApproval(ExtendedApprovalArguments.Request request)
    {
        switch (request.Kind)
        {
            case ExtendedApprovalArguments.Kind.Show:
                ChangeReviewerModel(extended: true, show: true, enabled: null, selection: null);
                return;
            case ExtendedApprovalArguments.Kind.Switch:
                ChangeReviewerModel(extended: true, show: false, request.Enabled, selection: null);
                return;
            case ExtendedApprovalArguments.Kind.Model:
                ChangeReviewerModel(extended: true, show: false, enabled: null, request.Value);
                return;
            case ExtendedApprovalArguments.Kind.Thinking:
                ChangeReviewerThinking(extended: true, request.Value);
                return;
            case ExtendedApprovalArguments.Kind.Slot:
                ChangeReviewerSlot(extended: true, request.Slot);
                return;
            case ExtendedApprovalArguments.Kind.Trigger:
                if (!ReviewRiskLevel.TryParse(request.Value, out var trigger))
                {
                    Error("Extended approval trigger is low, medium, or high.");
                    return;
                }

                ChangeExtendedApprovalTrigger(trigger);
                return;
            case ExtendedApprovalArguments.Kind.Primary:
                ChangeExtendedApprovalPrimary(request.Enabled == true);
                return;
            default:
                Error("Unknown extended approval command.");
                return;
        }
    }

    private void ChangeExtendedApprovalTrigger(ReviewRiskLevel trigger)
    {
        var note = "Extended approval trigger  " + DisplayCase.Token(trigger.Value);
        if (SettingsBusy)
        {
            _pendingExtendedApprovalTrigger = trigger == _settings.ExtendedApproval.Trigger ? null : trigger;
            ReportPendingReviewerSetting(_pendingExtendedApprovalTrigger is not null, note);
            return;
        }

        SaveSettings(current => current.WithExtendedApproval(current.ExtendedApproval.WithTrigger(trigger)));
        RebuildExecutors();
        RefreshChrome();
        Note(note);
    }

    private void ChangeExtendedApprovalPrimary(bool include)
    {
        var note = "Extended approval primary review  " + (include ? "On" : "Off");
        if (SettingsBusy)
        {
            _pendingExtendedApprovalPrimary = include == _settings.ExtendedApproval.IncludePrimaryReview ? null : include;
            ReportPendingReviewerSetting(_pendingExtendedApprovalPrimary.HasValue, note);
            return;
        }

        SaveSettings(current => current.WithExtendedApproval(current.ExtendedApproval.WithIncludePrimaryReview(include)));
        RebuildExecutors();
        RefreshChrome();
        Note(note);
    }

    private void ReportPendingReviewerSetting(bool pending, string note)
    {
        if (pending)
        {
            Deferred(note);
        }
        else
        {
            KeepActive(note);
        }
    }

    private ApprovalModelSettings Reviewer(bool extended) => ReviewerOf(_settings, extended);

    private static ApprovalModelSettings ReviewerOf(HarnessSettings settings, bool extended) =>
        extended ? settings.ExtendedApproval.Reviewer : settings.ApprovalModel;

    private static HarnessSettings WithReviewer(
        HarnessSettings settings,
        bool extended,
        ApprovalModelSettings reviewer) =>
        extended
            ? settings.WithExtendedApproval(settings.ExtendedApproval.WithReviewer(reviewer))
            : settings.WithApprovalModel(reviewer);

    private static string ReviewerNoun(bool extended) =>
        extended ? "extended approval model" : "approval model";

    private static string ReviewerTitle(bool extended) =>
        extended ? "Extended approval" : "Approval";

    private string DescribeReviewer(bool extended) =>
        extended ? _settings.ExtendedApproval.Describe() : _settings.ApprovalModel.Describe();

    /// <summary>
    /// Takes the saved gear, and the saved tier and speed when the saved
    /// selection names the same model. A launch gear or slot stays process-only.
    /// </summary>
    private static ApprovalModelSettings Retune(ApprovalModelSettings next, ApprovalModelSettings saved)
    {
        var sameModel = string.Equals(next.Provider, saved.Provider, StringComparison.Ordinal)
            && string.Equals(next.Model, saved.Model, StringComparison.Ordinal);
        return sameModel
            ? next.WithTuningFrom(saved)
            : next.WithThinkingEffort(saved.ThinkingEffort);
    }

    private static bool TakeSideModelSelectionFlag(ref string selection)
    {
        var flag = SessionOptionCatalog.SideModelSelectionFlag;
        if (!selection.StartsWith(flag, StringComparison.OrdinalIgnoreCase)
            || (selection.Length > flag.Length && !char.IsWhiteSpace(selection[flag.Length])))
        {
            return false;
        }

        selection = selection[flag.Length..].TrimStart();
        return true;
    }

    private void ChangeReviewerModel(bool extended, bool show, bool? enabled, string? selection)
    {
        if (show)
        {
            Note(DescribeReviewer(extended));
            return;
        }

        if (_turnActive)
        {
            Error("Finish the current turn before changing the " + ReviewerNoun(extended) + ".");
            return;
        }

        var current = Reviewer(extended);
        var saved = ReviewerOf(_persisted, extended);
        var selectionText = selection ?? string.Empty;
        var selectionOnly = TakeSideModelSelectionFlag(ref selectionText);
        ApprovalModelSettings next;
        if (enabled is bool on)
        {
            if (on && !current.HasSelection)
            {
                Error("Set an " + ReviewerNoun(extended) + " before turning it on.");
                return;
            }

            next = on ? current.EnabledCopy() : current.DisabledCopy();
        }
        else if (!TrySelectReviewerModel(extended, selectionText, !selectionOnly || current.Enabled, out next, out var selectError))
        {
            Error(selectError);
            return;
        }

        if (!TryPrepareReviewerClient(next, out var client, out var prepareError))
        {
            Error(prepareError);
            return;
        }

        // A launch gear or slot is process-only. This command changes the
        // switch or the selection, so the saved tuning stays what config.json held.
        var persistedNext = Retune(next, saved);
        if (selectionOnly)
        {
            persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
        }

        HarnessSettings updated;
        HarnessSettings persisted;
        try
        {
            updated = WithReviewer(_settings, extended, next);
            persisted = WithReviewer(_persisted, extended, persistedNext);
        }
        catch (InvalidOperationException exception)
        {
            if (client is not null && !ReferenceEquals(client, _client))
            {
                DisposeClient(client);
            }

            Error(exception.Message);
            return;
        }

        _settings = updated;
        _persisted = persisted;
        _settingsStore.Save(_persisted);
        ReplaceReviewerClient(extended, next, client);
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        Note(DescribeReviewer(extended));
    }

    private bool TryReviewerModel(bool extended, out ModelSettings model)
    {
        model = null!;
        var reviewer = Reviewer(extended);
        try
        {
            model = _settings.Catalog.GetModel(
                new ProviderName(reviewer.Provider!),
                reviewer.Model!);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            Error(exception.Message);
            return false;
        }
    }

    private void ChangeReviewerThinking(bool extended, string? effort)
    {
        var reviewer = Reviewer(extended);
        var noun = ReviewerNoun(extended);
        if (!reviewer.HasSelection)
        {
            Error("Set an " + noun + " before changing its thinking gear.");
            return;
        }

        if (!TryReviewerModel(extended, out var model))
        {
            return;
        }

        if (!model.Thinking)
        {
            Error("The " + noun + " does not support thinking.");
            return;
        }

        ref var pending = ref (extended ? ref _pendingExtendedApprovalThinking : ref _pendingApprovalThinking);
        var selection = pending ?? reviewer.ThinkingEffort;
        if (effort is null)
        {
            selection = ThinkingSelection.Next(selection, model);
        }
        else
        {
            ThinkingSelection parsed;
            try
            {
                parsed = ThinkingSelection.Parse(effort);
            }
            catch (ArgumentException exception)
            {
                Error(exception.Message);
                return;
            }

            if (parsed == ThinkingSelection.Off && !model.ThinkingCanDisable)
            {
                Error("The " + noun + " cannot disable thinking.");
                return;
            }

            if (parsed != ThinkingSelection.Default
                && parsed != ThinkingSelection.Off
                && !model.AllowsEffort(parsed.Value))
            {
                Error(
                    $"Thinking effort '{parsed.Value}' is not available for the {noun}.");
                return;
            }

            selection = parsed;
        }

        var note = ReviewerTitle(extended) + " thinking  " + ThinkingLabel.For(selection);
        if (SettingsBusy)
        {
            pending = selection == reviewer.ThinkingEffort ? null : selection;
            ReportPendingReviewerSetting(pending is not null, note);
            return;
        }

        SaveSettings(current => WithReviewer(
            current,
            extended,
            ReviewerOf(current, extended).WithThinkingEffort(selection)));
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        Note(note);
    }

    private void ChangeReviewerSlot(bool extended, ApprovalSlotArguments.Request request)
    {
        var reviewer = Reviewer(extended);
        var noun = ReviewerNoun(extended);
        var label = SlotLabel(request.Slot);
        if (!reviewer.HasSelection)
        {
            Error("Set an " + noun + " before changing its " + label.ToLowerInvariant() + ".");
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before switching the " + noun + " " + label.ToLowerInvariant() + ".");
            return;
        }

        if (!TryReviewerModel(extended, out var model))
        {
            return;
        }

        if (!TrySelectSlot(request, model, reviewer.ServiceTier, reviewer.Speed, reviewer.ContextWindow, noun, out var selected))
        {
            return;
        }

        ApprovalModelSettings Apply(ApprovalModelSettings value) => request.Slot switch
        {
            SideModelSlot.ServiceTier => value.WithServiceTier(selected.Token),
            SideModelSlot.Speed => value.WithSpeed(selected.Token),
            _ => value.WithContextWindow(selected.Window)
        };

        _settings = WithReviewer(_settings, extended, Apply(reviewer));
        // A launch selection of another model keeps this slot process-only.
        var saved = ReviewerOf(_persisted, extended);
        if (string.Equals(saved.Provider, reviewer.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, reviewer.Model, StringComparison.Ordinal))
        {
            _persisted = WithReviewer(_persisted, extended, Apply(saved));
            _settingsStore.Save(_persisted);
        }

        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        Note(ReviewerTitle(extended) + " " + SlotNote(request.Slot, selected));
    }

    private static string SlotLabel(SideModelSlot slot) => slot switch
    {
        SideModelSlot.ServiceTier => "Service tier",
        SideModelSlot.Speed => "Speed",
        _ => "Context window"
    };

    private static string SlotNote(SideModelSlot slot, (string? Token, int? Window) selected) => slot switch
    {
        SideModelSlot.ServiceTier => "tier  " + (selected.Token is null ? "not set" : DisplayCase.Token(selected.Token)),
        SideModelSlot.Speed => "speed  " + (selected.Token is null ? "not set" : DisplayCase.Token(selected.Token)),
        _ => "context  " + (selected.Window is int window ? ContextWindowSelection.Format(window) : "not set")
    };

    /// <summary>
    /// Resolves a side model's tier, speed, or context command. A bare word
    /// cycles through the model's values and back to unset; a value must be
    /// one the model lists. Unset sends no tier or speed and uses the model's
    /// first declared context budget.
    /// </summary>
    private bool TrySelectSlot(
        ApprovalSlotArguments.Request request,
        ModelSettings model,
        string? serviceTier,
        string? speed,
        int? contextWindow,
        string noun,
        out (string? Token, int? Window) selected)
    {
        selected = default;
        var label = SlotLabel(request.Slot);
        if (request.Slot == SideModelSlot.Context)
        {
            var windows = model.ContextWindows;
            if (windows.Count < 2)
            {
                Error("The " + noun + " has one context budget.");
                return false;
            }

            if (request.Token is null)
            {
                // Unset is the first budget, so cycling past the last budget returns to unset.
                var index = IndexOf(windows, contextWindow ?? windows[0]);
                var next = windows[(index + 1) % windows.Count];
                selected = (null, next == windows[0] ? null : next);
                return true;
            }

            if (!ContextWindowSelection.TryParse(request.Token, out var window) || !windows.Contains(window))
            {
                Error(label + " is not available for the " + noun + ". Available: "
                    + string.Join(", ", windows.Select(ContextWindowSelection.Format)));
                return false;
            }

            selected = (null, window);
            return true;
        }

        var tokens = request.ServiceTier ? model.ServiceTiers : model.Speeds;
        if (tokens.Count == 0)
        {
            Error(label + " is not available for the " + noun + ".");
            return false;
        }

        if (request.Token is null)
        {
            selected = (CatalogSlots.Next(request.ServiceTier ? serviceTier : speed, tokens), null);
            return true;
        }

        if (CatalogToken.IsUnset(request.Token))
        {
            return true;
        }

        if (!CatalogToken.TryNormalize(request.Token, out var token) || !CatalogSlots.Contains(tokens, token))
        {
            Error(label + " is not available for the " + noun + ". Available: unset, " + string.Join(", ", tokens));
            return false;
        }

        selected = (token, null);
        return true;
    }

    private static int IndexOf(IReadOnlyList<int> windows, int window)
    {
        for (var index = 0; index < windows.Count; index++)
        {
            if (windows[index] == window)
            {
                return index;
            }
        }

        return -1;
    }

    private bool TrySelectReviewerModel(
        bool extended,
        string selectionText,
        bool enabled,
        out ApprovalModelSettings settings,
        out string error)
    {
        settings = ApprovalModelSettings.Off;
        var current = Reviewer(extended);
        var currentProvider = current.Provider is string stored
            ? new ProviderName(stored)
            : _settings.Provider;
        if (!ModelSelection.TryResolve(
                _settings.Catalog,
                currentProvider,
                selectionText,
                out var selection,
                out error)
            || selection is null)
        {
            error = (error ?? string.Empty).Replace(
                "/model",
                extended ? "/approval extended" : "/approval model",
                StringComparison.Ordinal);
            return false;
        }

        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        settings = new ApprovalModelSettings(
            enabled,
            selection.Provider.Value,
            selection.Model,
            current.ThinkingEffort,
            sameModel ? current.ServiceTier : null,
            sameModel ? current.Speed : null,
            sameModel ? current.ContextWindow : null);
        error = string.Empty;
        return true;
    }

    private bool TryPrepareReviewerClient(
        ApprovalModelSettings settings,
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
            client = CreateClient(approvalSettings, auxiliary: true);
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
            ReleaseExtendedClient();
            if (client is not null)
            {
                _extendedClient = client;
                _extendedClientKey = ApprovalClientKey(settings);
            }

            return;
        }

        ReleaseApprovalClient();
        _clientView.ReleaseReview();
        if (client is null)
        {
            return;
        }

        _approvalClient = client;
        _approvalClientKey = ApprovalClientKey(settings);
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
        else if (!ContextWindowSelection.TryParse(argument, out selected) || !windows.Contains(selected))
        {
            Error("Context window is not available for this model. Available: "
                + string.Join(", ", windows.Select(ContextWindowSelection.Format)));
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
        _clientView.ReleaseSession(_client, _multimodalClient);
        ReleaseDescriptionClients();
        ReleaseFittedApprovalClient();
        if (!RefreshSummaryClient(out var summaryError))
        {
            Error(summaryError);
        }

        // Review captured the previous client. Rebind it after the cap changes.
        RebuildExecutors();

        RefreshChrome();
        ShowUsage(ShownUsage(), ShownCumulative());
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
        else if (!CatalogToken.TryNormalize(argument, out var token) || !CatalogSlots.Contains(tokens, token))
        {
            Error(
                label + " is not available for this model. Available: unset, " + string.Join(", ", tokens));
            return;
        }
        else
        {
            selected = token;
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
    private void DeferModel(ModelSelection selection, bool active)
    {
        if (active)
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

        if ((_pendingImages.Count > 0 || HasReferencedImages()) && !next.ActiveModel.ImageInput)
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
        _clientView.ReleaseSession(_client, _multimodalClient);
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
            if ((_pendingImages.Count > 0 || HasReferencedImages()) && nextMultimodal is null)
            {
                DisposeClient(nextClient);
                error = "The selected model cannot continue a session containing images.";
                return false;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DisposeClient(nextClient);
            error = exception.Message;
            return false;
        }

        var previous = _client;
        var previousMultimodal = _multimodalClient;
        _client = nextClient;
        _multimodalClient = nextMultimodal;
        if (!next.CompactionModel.Enabled)
        {
            ReleaseCompactionClient();
            _compactor = CreateCompactor();
        }

        if (!ReferenceEquals(previous, nextClient)
            && !ReferenceEquals(previous, _approvalClient)
            && !ReferenceEquals(previous, _compactionClient))
        {
            DisposeClient(previous);
        }

        if (!ReferenceEquals(previousMultimodal, nextMultimodal))
        {
            DisposeClient(previousMultimodal);
        }

        error = string.Empty;
        return true;
    }

    private bool RefreshSummaryClient(out string error)
    {
        error = string.Empty;
        if (!_settings.CompactionModel.Enabled)
        {
            ReleaseCompactionClient();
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

    private void ReleaseDescriptionClient(ResourceKind kind)
    {
        if (!_descriptionClients.Remove(kind, out var client))
        {
            return;
        }

        if (!ReferenceEquals(client, _multimodalClient))
        {
            DisposeClient(client);
        }
    }

    private void ReleaseDescriptionClients()
    {
        foreach (var kind in ResourceKinds.All)
        {
            ReleaseDescriptionClient(kind);
        }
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
            selected = ThinkingSelection.Next(_pendingThinking ?? _thinkingEffort, model);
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
            if (selected == _thinkingEffort)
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

    private void ChangeEstimatedTokens(string argument)
    {
        bool enabled;
        if (string.IsNullOrWhiteSpace(argument))
        {
            enabled = !_settings.EstimatedTokens;
        }
        else if (!TryParseToggle(argument, out enabled))
        {
            Error("Estimated tokens is on or off.");
            return;
        }

        SaveSettings(current => current.WithEstimatedTokens(enabled));
        PublishPreferences();
        Note(
            "Estimated tokens  " + (_settings.EstimatedTokens ? "On" : "Off"));
    }

    private void ChangeTodos(string argument)
    {
        var parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            ShowTodoList();
            return;
        }

        var value = parts.Length > 1 ? parts[1] : string.Empty;
        if (parts[0].Equals("bar", StringComparison.OrdinalIgnoreCase))
        {
            bool enabled;
            if (value.Length == 0)
            {
                enabled = !_settings.TodoBar;
            }
            else if (!TryParseToggle(value, out enabled))
            {
                Error("Todo bar is on or off.");
                return;
            }

            SaveSettings(current => current.WithTodoBar(enabled));
            PublishPreferences();
            Note("Todo bar  " + (_settings.TodoBar ? "On" : "Off"));
            return;
        }

        if (parts[0].Equals("rows", StringComparison.OrdinalIgnoreCase))
        {
            if (value.Length == 0)
            {
                Note($"Todo bar rows  {_settings.TodoBarRows}");
                return;
            }

            if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rows)
                || rows is < HarnessSettings.MinimumTodoBarRows or > HarnessSettings.MaximumTodoBarRows)
            {
                Error(
                    $"Todo bar rows is a number from {HarnessSettings.MinimumTodoBarRows} "
                    + $"to {HarnessSettings.MaximumTodoBarRows}.");
                return;
            }

            SaveSettings(current => current.WithTodoBarRows(rows));
            PublishPreferences();
            Note($"Todo bar rows  {_settings.TodoBarRows}");
            return;
        }

        Error("Usage: /todos, /todos bar [on|off], or /todos rows [3-10].");
    }

    private void ChangeVerbose(string argument)
    {
        if (!VerboseChangeArguments.TryParse(argument, out var target, out var enabled, out var error))
        {
            Error(error);
            return;
        }

        if (target is null)
        {
            Note(
                "Verbose tools  " + (_settings.VerboseTools ? "On" : "Off")
                + "  ·  Verbose commands  "
                + (_settings.VerboseCommands ? "On" : "Off")
                + "  ·  Verbose results  "
                + (_settings.VerboseResults ? "On" : "Off")
                + "  ·  Verbose calls  "
                + (_settings.VerboseCalls ? "On" : "Off")
                + "  ·  Verbose approvals  "
                + (_settings.VerboseApprovals ? "On" : "Off")
                + "  ·  Verbose review  "
                + (_settings.VerboseReview ? "On" : "Off")
                + "  ·  Verbose thinking  "
                + (_settings.VerboseThinking ? "On" : "Off"));
            return;
        }

        switch (target.Value)
        {
            case VerboseTarget.Tools:
                SetVerbose(
                    VerboseTarget.Tools,
                    enabled is bool toolsEnabled ? toolsEnabled : !_settings.VerboseTools);
                Note("Verbose tools  " + (_settings.VerboseTools ? "On" : "Off"));
                break;
            case VerboseTarget.Commands:
                SetVerbose(
                    VerboseTarget.Commands,
                    enabled is bool commandsEnabled ? commandsEnabled : !_settings.VerboseCommands);
                Note("Verbose commands  " + (_settings.VerboseCommands ? "On" : "Off"));
                break;
            case VerboseTarget.Results:
                SetVerbose(
                    VerboseTarget.Results,
                    enabled is bool resultsEnabled ? resultsEnabled : !_settings.VerboseResults);
                Note("Verbose results  " + (_settings.VerboseResults ? "On" : "Off"));
                break;
            case VerboseTarget.Calls:
                SetVerbose(
                    VerboseTarget.Calls,
                    enabled is bool callsEnabled ? callsEnabled : !_settings.VerboseCalls);
                Note("Verbose calls  " + (_settings.VerboseCalls ? "On" : "Off"));
                break;
            case VerboseTarget.Approvals:
                SetVerbose(
                    VerboseTarget.Approvals,
                    enabled is bool approvalsEnabled ? approvalsEnabled : !_settings.VerboseApprovals);
                Note("Verbose approvals  " + (_settings.VerboseApprovals ? "On" : "Off"));
                break;
            case VerboseTarget.Review:
                SetVerbose(
                    VerboseTarget.Review,
                    enabled is bool reviewEnabled ? reviewEnabled : !_settings.VerboseReview);
                Note("Verbose review  " + (_settings.VerboseReview ? "On" : "Off"));
                break;
            case VerboseTarget.Thinking:
                SetVerbose(
                    VerboseTarget.Thinking,
                    enabled is bool thinkingEnabled ? thinkingEnabled : !_settings.VerboseThinking);
                Note("Verbose thinking  " + (_settings.VerboseThinking ? "On" : "Off"));
                break;
            default:
                return;
        }
    }

    private static bool TryParseToggle(string argument, out bool enabled)
    {
        enabled = false;
        var value = argument.Trim();
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase)
            || value.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }

        if (value.Equals("off", StringComparison.OrdinalIgnoreCase)
            || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private void ChangeModel(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
        {
            Note(
                ModelSelection.FormatCatalog(
                    _settings.Catalog,
                    _settings.Provider,
                    _settings.Model));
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

        var active = selection.Provider == _settings.Provider
            && string.Equals(selection.Model, _settings.Model, StringComparison.Ordinal);
        if (SettingsBusy)
        {
            DeferModel(selection, active);
            return;
        }

        if (active)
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
            if ((_pendingImages.Count > 0 || HasReferencedImages())
                && nextMultimodalClient is null)
            {
                DisposeClient(nextClient);
                Error(
                    "The selected model cannot continue a session containing images.");
                return;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DisposeClient(nextClient);
            Error(exception.Message);
            return;
        }

        var previous = _client;
        var previousMultimodal = _multimodalClient;
        _client = nextClient;
        _multimodalClient = nextMultimodalClient;
        if (!_settings.CompactionModel.Enabled)
        {
            ReleaseCompactionClient();
            _compactor = CreateCompactor();
        }
        _settings = nextSettings;
        _persisted = _persisted.WithSelection(selection.Provider, selection.Model);
        _settingsStore.Save(_persisted);
        _clientView.ReleaseSession(_client, _multimodalClient);
        if (!ReferenceEquals(previous, _approvalClient)
            && !ReferenceEquals(previous, _compactionClient))
        {
            DisposeClient(previous);
        }

        DisposeClient(previousMultimodal);
        ReplaceLiveSystem();
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        ShowUsage(ShownUsage(), ShownCumulative());
        Note("Model  " + selection);
    }

    private void ExportSession(string argument)
    {
        if (_turnActive)
        {
            Error("Finish the current turn before exporting.");
            return;
        }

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
            WriteExportUsage();
            return;
        }

        if (!ExportSessionArguments.TryParse(tokens, out var options, out var parseError))
        {
            if (parseError.Length > 0)
            {
                Error(parseError);
                return;
            }

            WriteExportUsage();
            return;
        }

        switch (options.Format)
        {
            case "markdown":
                ExportMarkdown(options.Path, options.IncludeSystem);
                return;
            case "json":
                ExportJson(options.Path, options.IncludeSystem);
                return;
            default:
                WriteExportUsage();
                return;
        }
    }

    private void ExportMarkdown(string? explicitPath, bool includeSystem)
    {
        if (!TryResolveExportOutputPath(explicitPath, ".md", out var path, out var error))
        {
            Error(error);
            return;
        }

        WriteExportFile(path, RenderMarkdownExport(includeSystem));
    }

    private void ExportJson(string? explicitPath, bool includeSystem)
    {
        if (!TryResolveExportOutputPath(explicitPath, ".json", out var path, out var error))
        {
            Error(error);
            return;
        }

        WriteExportFile(path, RenderJsonExport(includeSystem));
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
        content = null;
        error = string.Empty;
        if (_turnActive)
        {
            error = "Finish the current turn before exporting.";
            return false;
        }

        switch (format.Trim().ToLowerInvariant())
        {
            case "markdown":
                content = new SessionExportContent(_sessionId + ".md", "text/markdown", RenderMarkdownExport(includeSystem));
                return true;
            case "json":
                content = new SessionExportContent(_sessionId + ".json", "application/json", RenderJsonExport(includeSystem));
                return true;
            default:
                error = "Export format must be markdown or json.";
                return false;
        }
    }

    private string RenderMarkdownExport(bool includeSystem) =>
        TranscriptExport.RenderMarkdown(
            CreateExportMetadata(),
            TranscriptExport.ConversationItems(ArchiveSnapshot()),
            _todos.Snapshot(),
            includeSystem ? CurrentSystemText() : null);

    private string RenderJsonExport(bool includeSystem) =>
        SessionJsonExport.Render(
            CreateExportMetadata(),
            CreateExportDocument(),
            includeSystem ? CurrentSystemText() : null);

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
            if (!TryResolveExportDirectory(out var exportRoot, out var resolveError))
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

    private void WriteExportUsage()
    {
        if (!TryResolveExportDirectory(out var directory, out var error))
        {
            Error(error);
            return;
        }

        Note(ExportText.Usage(_sessionId, directory));
    }

    private bool TryResolveExportDirectory(out string directory, out string error) =>
        ExportDirectory.TryResolve(_settings.ExportDirectory, _home, _workspace.Root, out directory, out error);

    private bool TryResolveExportOutputPath(
        string? explicitPath,
        string extension,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(explicitPath))
        {
            if (!TryResolveExportDirectory(out var exportRoot, out error))
            {
                return false;
            }

            if (!ExportFilesystem.TryEnsureDirectory(exportRoot, out error))
            {
                return false;
            }

            fullPath = Path.Combine(exportRoot, _sessionId + extension);
            return true;
        }

        if (!ExportPath.TryResolveOutputPath(explicitPath, _workspace.Root, _home, out fullPath, out error))
        {
            return false;
        }

        if (Directory.Exists(fullPath)
            || explicitPath.EndsWith('/')
            || explicitPath.EndsWith('\\'))
        {
            if (!ExportFilesystem.TryEnsureDirectory(fullPath, out error))
            {
                return false;
            }

            fullPath = Path.Combine(fullPath, _sessionId + extension);
        }

        return true;
    }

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

    private SessionDocument CreateExportDocument()
    {
        var document = CreateDocument();
        document.Items = TranscriptCodec.Write(TranscriptExport.ConversationItems(ArchiveSnapshot()));
        document.UpdatedUtc = DateTimeOffset.UtcNow;
        document.Children = document.Children.Select(child => child with
        {
            Images = [.. SessionMapper.WriteImages(_sessionStore.ReadImages(child.Images).Values),
                .. child.Images.Where(image => !_sessionStore.ReadImages(child.Images).ContainsKey(image.Number))]
        }).ToList();
        return document;
    }
    private void WriteExportFile(string path, string contents)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)
                && !ExportFilesystem.TryEnsureDirectory(directory, out var ensureError))
            {
                Error(ensureError);
                return;
            }

            File.WriteAllText(path, contents, Encoding.UTF8);
            Note("Exported  " + path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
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

        if (!PromptSetChangeArguments.TryParseName(tokens, out var requested, out var parseError))
        {
            Error(parseError);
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

        var resolution = ResolvePrompts();
        _promptResolution = resolution;
        _prompts = resolution.Prompts;
        ReplaceLiveSystem();
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        WritePromptNotes();
        Note("Prompt set  " + resolution.PromptSet);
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
            Note(PromptAttachmentText.Format(_promptResolution));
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

        var resolution = ResolvePrompts();
        _promptResolution = resolution;
        _prompts = resolution.Prompts;
        ReplaceLiveSystem();
        RebuildExecutors();
        RefreshSlashCommands();
        RefreshChrome();
        WritePromptNotes();
        var status = PromptAttachmentText.Status(resolution);
        Note(status.Length == 0 ? "Prompt attachments  none" : "Prompt attachments  " + status);
    }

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
        if (_multimodalClient is null)
        {
            Error(
                "The selected model and provider do not support image input.");
            return;
        }

        IReadOnlyList<string> paths;
        try
        {
            paths = string.IsNullOrWhiteSpace(argument)
                ? []
                : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        if (paths.Count != 1)
        {
            Error("Usage: /attach <workspace-image-path>");
            return;
        }

        if (!TryLoadImageFile(paths[0], out var image, out var path, out var error))
        {
            Error(error);
            return;
        }

        _pendingImages.Add((image.Number, CurrentOrigin));
        Note($"Attached  {image.Marker}  {Path.GetFileName(path)}");
    }

    /// <summary>
    /// Attaches an image file to the unsent draft with the same path
    /// resolution and checks as <c>/attach</c>: an existing file the
    /// workspace resolver accepts, the host size limit, and a PNG, JPEG, GIF,
    /// or WebP signature. The draft rules match <see cref="TryAttachImage"/>:
    /// put the returned trusted marker in the submitted text. Writes nothing
    /// to the transcript.
    /// </summary>
    public bool TryAttachImageFile(string path, out ImageAttachment? image, out string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        image = null;
        if (_multimodalClient is null)
        {
            error = "The selected model and provider do not support image input.";
            return false;
        }

        if (!TryLoadImageFile(path, out var loaded, out _, out error))
        {
            return false;
        }

        _draftImages[loaded.Number] = CurrentOrigin;
        image = loaded;
        return true;
    }

    private bool TryLoadImageFile(string argument, out ImageAttachment image, out string path, out string error)
    {
        image = null!;
        if (!_workspace.TryResolveExistingFile(argument, out path, out error))
        {
            return false;
        }

        try
        {
            image = ImageFile.Load(path, ReserveImageNumber());
            AddImage(image);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or NotSupportedException)
        {
            error = "Image attachment failed  " + exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Reads an image from the system clipboard, attaches it to the draft, and
    /// returns its trusted marker, or null when no image was attached.
    /// </summary>
    public async Task<string?> PasteClipboardImageAsync(
        CancellationToken cancellationToken)
    {
        if (_multimodalClient is null)
        {
            Error(
                "The selected model and provider do not support image input.");
            return null;
        }

        var (image, error) = await ClipboardImageReader.TryReadAsync(
            ReserveImageNumber(),
            cancellationToken);
        if (image is null)
        {
            Error(error);
            return null;
        }

        AddImage(image);
        _draftImages[image.Number] = CurrentOrigin;
        return image.Marker;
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
        out string error)
    {
        image = null;
        error = string.Empty;
        if (_multimodalClient is null)
        {
            error = "The selected model and provider do not support image input.";
            return false;
        }

        if (data.IsEmpty)
        {
            error = "The image is empty.";
            return false;
        }

        if (data.Length > ImageFile.MaximumBytes)
        {
            error = "The image exceeds the 20 MiB host limit.";
            return false;
        }

        var mimeType = ImageFile.DetectMimeType(data.Span);
        if (mimeType is null)
        {
            error = "The image is not a supported PNG, JPEG, GIF, or WebP image.";
            return false;
        }

        image = new ImageAttachment(ReserveImageNumber(), mimeType, data);
        AddImage(image);
        _draftImages[image.Number] = CurrentOrigin;
        return true;
    }

    /// <summary>
    /// The image a marker in this session refers to, when the session still
    /// holds it. Child images are not included.
    /// </summary>
    public bool TryGetImage(int number, out ImageAttachment? image)
    {
        lock (_imagesGate)
        {
            return _images.TryGetValue(number, out image);
        }
    }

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
        var planDefinitions = _multimodalClient is null
            ? _planExecutor.Definitions
            : _planMultimodalExecutor.Definitions;
        var workDefinitions = _multimodalClient is null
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

        var planToolCount = _multimodalClient is null
            ? _planExecutor.Definitions.Count
            : _planMultimodalExecutor.Definitions.Count;
        var workToolCount = _multimodalClient is null
            ? _workExecutor.Definitions.Count
            : _workMultimodalExecutor.Definitions.Count;
        lock (_usageGate)
        {
            _shownUsage = _ledger.Usage;
            _shownCumulative = _ledger.CumulativeUsage;
        }

        Publish(new StatusReported(
            new SessionStatus(
                SessionId: _sessionId,
                StartedUtc: _sessionCreatedUtc,
                WorkspaceRoot: _workspace.Root,
                PlanMode: _planMode,
                Approval: _approval,
                Thinking: CurrentThinkingStatus(),
                PromptSet: _promptResolution.PromptSet,
                Provider: _settings.Provider.Value,
                Model: _settings.Model,
                ContextWindow: _settings.ContextWindow,
                Usage: _ledger.Usage,
                UserTurns: _ledger.UserTurns,
                ModelCalls: _ledger.ModelCalls,
                ToolCalls: _ledger.ToolCalls,
                QueuedMessages: _queue.Count + _deferredStops.Count,
                Todos: _todos.Count,
                SkillsEnabled: _settings.Skills,
                ExternalToolsEnabled: _settings.ExternalTools,
                EstimatedTokensEnabled: _settings.EstimatedTokens,
                VerboseToolsEnabled: _settings.VerboseTools,
                VerboseCommandsEnabled: _settings.VerboseCommands,
                VerboseResultsEnabled: _settings.VerboseResults,
                VerboseCallsEnabled: _settings.VerboseCalls,
                VerboseApprovalsEnabled: _settings.VerboseApprovals,
                VerboseThinkingEnabled: _settings.VerboseThinking,
                VerboseReviewEnabled: _settings.VerboseReview,
                PlanTools: planToolCount,
                WorkTools: workToolCount,
                ExternalTools: _external.Tools.Count,
                PluginsEnabled: _settings.Plugins,
                Plugins: _loadedPlugins.Plugins.Count,
                CumulativeUsage: _ledger.CumulativeUsage,
                CustomStatusLineEnabled: _settings.StatusLine.Enabled,
                ApprovalModel: _settings.ApprovalModel.Enabled
                    ? ReviewerStatus(_settings.ApprovalModel)
                    : null,
                ApprovalThinking: _settings.ApprovalModel.Enabled
                    ? ReviewerThinkingStatus(_settings.ApprovalModel)
                    : null,
                Retry: DescribeRetry(_settings.Retry),
                ApprovalRetry: DescribeRetry(_settings.ApprovalRetry),
                CompactionModel: CompactionModelStatus(),
                MicroCompaction: DescribeMicroCompaction(_settings.MicroCompaction),
                GlobalRulesEnabled: _settings.RuleFiles.Global,
                ProjectRulesEnabled: _settings.RuleFiles.Project,
                ServiceTier: CatalogSlotStatus.For("Tier", _settings.ServiceTier),
                Speed: CatalogSlotStatus.For("Speed", _settings.Speed),
                McpEnabled: _settings.Mcp,
                McpServers: _mcp.Servers.Count(server => server.Status == McpConnectionStatus.Connected),
                McpTools: _mcp.Tools.Count,
                ExtendedApprovalModel: _settings.ExtendedApproval.Enabled
                    ? ReviewerStatus(_settings.ExtendedApproval.Reviewer)
                    : null,
                ExtendedApprovalThinking: _settings.ExtendedApproval.Enabled
                    ? ReviewerThinkingStatus(_settings.ExtendedApproval.Reviewer)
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

    private void ChangeStatusLine(string argument)
    {
        IReadOnlyList<string> tokens;
        try
        {
            tokens = string.IsNullOrWhiteSpace(argument) ? [] : CommandArguments.Split(argument);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        if (tokens.Count == 0)
        {
            Note(DescribeStatusLine());
            return;
        }

        StatusLineSettings statusLine;
        try
        {
            statusLine = tokens[0].ToLowerInvariant() switch
            {
                "on" when tokens.Count == 1 => _settings.StatusLine.WithEnabled(true),
                "off" when tokens.Count == 1 => _settings.StatusLine.WithEnabled(false),
                "reset" when tokens.Count == 1 => new StatusLineSettings(true, titleCase: _settings.StatusLine.TitleCase),
                "on" or "off" or "reset" => throw new ArgumentException(
                    "Status line on, off, and reset do not accept additional fields."),
                _ => _settings.StatusLine.WithFields(tokens, _loadedPlugins.StatusFieldNames)
            };
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        SaveSettings(current => current.WithStatusLine(statusLine));
        PublishPreferences();
        Note("Custom status line  " + (statusLine.Enabled ? "On" : "Off"));
    }

    private string DescribeStatusLine()
    {
        var text = new StringBuilder();
        text.Append("Custom status line  ");
        text.Append(_settings.StatusLine.Enabled ? "On" : "Off");
        text.Append("\nTitle case  ");
        text.Append(_settings.StatusLine.TitleCase ? "On" : "Off");
        text.Append("\nFields  ");
        text.Append(string.Join(' ', _settings.StatusLine.Fields));
        if (_settings.StatusLine.Rules.Count > 0)
        {
            text.Append("\nRules  ");
            text.Append(string.Join(' ', _settings.StatusLine.Rules.Select(rule =>
                rule.Keep ? rule.Field + " keep" : $"{rule.Field} hideBelow {rule.HideBelow}")));
        }

        if (_settings.StatusLine.DropOrder.Count > 0)
        {
            text.Append("\nHide first  ");
            text.Append(string.Join(' ', _settings.StatusLine.DropOrder));
        }

        text.Append("\nAvailable  ");
        text.Append(string.Join(' ', StatusLineSettings.AvailableFields));
        if (_loadedPlugins.StatusFields.Count > 0)
        {
            text.Append("\nPlugins");
            foreach (var field in _loadedPlugins.StatusFields)
            {
                text.Append('\n');
                text.Append(field.Name);
                text.Append("  ");
                text.Append(field.DirectoryName);
                if (!string.IsNullOrWhiteSpace(field.Description))
                {
                    text.Append("  ");
                    text.Append(field.Description);
                }
            }
        }

        var unavailable = new List<string>();
        foreach (var field in _settings.StatusLine.Fields)
        {
            if (!StatusLineSettings.AvailableFields.Contains(field, StringComparer.Ordinal)
                && !_loadedPlugins.StatusFieldNames.Contains(field))
            {
                unavailable.Add(field);
            }
        }

        if (unavailable.Count > 0)
        {
            text.Append("\nUnavailable  ");
            text.Append(string.Join(' ', unavailable));
        }

        return text.ToString();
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
            DisposeClient(next);
            throw;
        }

        DisposeClient();
        _client = next;
        _multimodalClient = multimodal;
        BindCompactor();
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
    private IStreamingChatClient CreateSideSessionClient() => CreateClient(_settings, auxiliary: true);

    private IStreamingMultimodalChatClient? CreateSideImageClient() =>
        CreateMultimodalClient(_settings, auxiliary: true);

    private ResourceDescriber? CreateImageDescriber()
    {
        var image = _settings.ResourceModels.Image;
        if (!image.Enabled)
        {
            return null;
        }

        var selected = _settings.ForResource(image);
        var system = ImageDescriptionPrompt.ComposeSystem(
            DescriptionContext(selected, "image"),
            _placeholders,
            _prompts.ImageSystem);
        return new ResourceDescriber(
            () => OpenDescriptionClient(ResourceKind.Image),
            system,
            image.ThinkingEffort.ToReasoningOptions(selected.ActiveModel),
            question => ImageDescriptionPrompt.UserText(question, _prompts.ImageUser, _placeholders));
    }

    /// <summary>The audio, video, and document description tools for the models that are on.</summary>
    private IReadOnlyDictionary<ResourceKind, ResourceDescriber> CreateResourceDescribers()
    {
        var describers = new Dictionary<ResourceKind, ResourceDescriber>();
        foreach (var kind in ResourceKinds.All)
        {
            var resource = _settings.ResourceModels.For(kind);
            if (kind == ResourceKind.Image || !resource.Enabled)
            {
                continue;
            }

            var selected = _settings.ForResource(resource);
            var prompt = _prompts.ResourceDescriptions.Single(item => item.Kind == kind);
            var system = prompt.ComposeSystem(DescriptionContext(selected, ResourceKinds.Word(kind)), _placeholders);
            describers[kind] = new ResourceDescriber(
                () => OpenDescriptionClient(kind),
                system,
                resource.ThinkingEffort.ToReasoningOptions(selected.ActiveModel),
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
        if (_descriptionClients.TryGetValue(kind, out var existing))
        {
            return existing;
        }

        var client = CreateMultimodalClient(
                _settings.ForResource(_settings.ResourceModels.For(kind)),
                auxiliary: true,
                kind)
            ?? throw new InvalidOperationException(
                $"The {ResourceKinds.Word(kind)} model does not accept {ResourceKinds.Word(kind)} input.");
        _descriptionClients[kind] = client;
        return client;
    }

    private IStreamingChatClient CreateSideReviewClient()
    {
        var approval = _settings.ApprovalModel;
        if (!approval.Enabled || approval.Provider is null || approval.Model is null)
        {
            throw new InvalidOperationException("Review is using the session model.");
        }

        return CreateClient(_settings.ForReviewer(approval), auxiliary: true);
    }

    /// <summary>
    /// Finds an account login by id: first-party integrations first, then the
    /// ones loaded plugins contributed, so a plugin cannot replace a built-in one.
    /// </summary>
    private IAuthenticationIntegration? FindIntegration(string id) =>
        _plugins.FindIntegration(id) ?? _loadedPlugins.FindIntegration(id);

    private ProviderRequestContext CaptureProviderRequest(HarnessSettings settings, bool auxiliary)
    {
        auxiliary |= _insideApprovalPolicy.Value;
        var ledger = Volatile.Read(ref _providerUsage);
        var parent = ledger.SessionId;
        var child = _childRequestId.Value;
        var scope = auxiliary ? "Auxiliary" : child is null ? "Main" : "Child";
        var startedUtc = DateTimeOffset.UtcNow;
        return new ProviderRequestContext(
            child ?? parent,
            child is null ? null : parent,
            usage =>
            {
                ledger.Record(scope, settings.Provider.Value, settings.Model, usage, startedUtc);
                PublishCacheUsage();
            },
            IsAuxiliary: auxiliary);
    }

    private IStreamingChatClient CreateClient(HarnessSettings settings, bool auxiliary = false)
    {
        if (!_credentials.TryOpen(settings.ActiveProvider, FindIntegration, out var credential, out var error))
        {
            throw new InvalidOperationException(error);
        }

        ProviderRequestContext RequestContext() => CaptureProviderRequest(settings, auxiliary);
        if (_loadedPlugins.TryCreateOverrideClient(settings, credential, RequestContext, out var overridden)
            && overridden is not null)
        {
            return overridden;
        }

        try
        {
            return _plugins.CreateClient(settings, credential, RequestContext);
        }
        catch (NotSupportedException) when (
            _loadedPlugins.TryCreateClient(settings, credential, RequestContext, out var client) && client is not null)
        {
            return client;
        }
    }

    private IStreamingMultimodalChatClient? CreateMultimodalClient(
        HarnessSettings settings,
        bool auxiliary = false,
        ResourceKind kind = ResourceKind.Image)
    {
        var modality = ResourceKinds.Modality(kind);
        if (!_credentials.TryOpen(settings.ActiveProvider, FindIntegration, out var credential, out var error))
        {
            throw new InvalidOperationException(error);
        }

        if (!ResourceKinds.Accepts(settings.ActiveModel, kind))
        {
            return null;
        }

        var protocol = settings.ActiveProvider.Protocol;
        IStreamingMultimodalChatClient? client;
        if (!_loadedPlugins.OverridesProtocol(settings)
            && _plugins.Clients.Any(factory => factory.CanCreate(protocol)))
        {
            client = _plugins.CreateMultimodalClient(
                settings, credential, () => CaptureProviderRequest(settings, auxiliary), _fileRequests);
        }
        else
        {
            client = _loadedPlugins.CreateMultimodal(settings, credential, () => CaptureProviderRequest(settings, auxiliary));
        }
        if (client is not null && !client.Capabilities.Inputs.Any(input => input.Modality == modality))
        {
            DisposeClient(client);
            return null;
        }
        return client;
    }

    private void DisposeClient()
    {
        ClearFailedRequestRetry();
        _clientView.ReleaseSession();
        _clientView.ReleaseReview();
        ReleaseExtendedClient();
        ReleaseApprovalClient();
        ReleaseCompactionClient();
        DisposeClient(_client);
        DisposeClient(_multimodalClient);
        ReleaseDescriptionClients();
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

    private async Task ChangeNotifyAsync(string argument, CancellationToken cancellationToken)
    {
        if (!OperatorNotifyArguments.TryParse(argument, out var action, out var error))
        {
            Error(error);
            return;
        }

        var current = _settings.OperatorNotify;
        switch (action)
        {
            case OperatorNotifyArguments.Action.Show:
                Note(OperatorNotifyArguments.Format(current));
                return;
            case OperatorNotifyArguments.Action.Test:
                Note(current.HasPlugin
                    ? "Running the operator notification plugin."
                    : "Running the operator notification command.");
                var failure = await _notifier.TestAsync(cancellationToken);
                if (failure is null)
                {
                    Note(current.HasPlugin
                        ? "Operator notification plugin returned."
                        : "Operator notification command exited with code 0.");
                }
                else
                {
                    Error("Operator notification test failed: " + failure);
                }

                return;
            case OperatorNotifyArguments.Action.On or OperatorNotifyArguments.Action.Off:
                var enabled = action == OperatorNotifyArguments.Action.On;
                if (enabled && !current.HasTarget)
                {
                    Error("Set operatorNotify.command or operatorNotify.plugin in config.json before turning notification on.");
                    return;
                }

                SaveSettings(settings => settings.WithOperatorNotify(settings.OperatorNotify.WithEnabled(enabled)));
                Note("Operator notification  " + (enabled ? "on" : "off"));
                return;
            default:
                Error(OperatorNotifyArguments.Usage);
                return;
        }
    }

    private void ChangeFormatters(string argument)
    {
        if (!FormatterArguments.TryParse(argument, out var action, out var value, out var error))
        {
            Error(error);
            return;
        }

        var current = _settings.Formatter;
        FormatterSettings? next;
        switch (action)
        {
            case FormatterArguments.Action.Show:
                Note(FormatterArguments.Format(current, _formatter.Status()));
                return;
            case FormatterArguments.Action.On:
                if (current.Entries.Count == 0)
                {
                    Error("Set formatter.entries in config.json before turning formatters on.");
                    return;
                }

                next = current.WithEnabled(true);
                break;
            case FormatterArguments.Action.Off:
                next = current.WithEnabled(false);
                break;
            case FormatterArguments.Action.EnableEntry or FormatterArguments.Action.DisableEntry:
                next = current.WithEntryEnabled(value, action == FormatterArguments.Action.EnableEntry);
                if (next is null)
                {
                    Error($"No formatter entry is named '{value}'. Entries are written in config.json.");
                    return;
                }

                break;
            case FormatterArguments.Action.Scope:
                next = current.WithScope(Enum.Parse<FormatterScope>(value, ignoreCase: true));
                break;
            case FormatterArguments.Action.LineEndings:
                next = current.WithLineEndings(Enum.Parse<FormatterLineEndings>(value, ignoreCase: true));
                break;
            case FormatterArguments.Action.Failures:
                next = current.WithReportFailures(value.Equals("on", StringComparison.OrdinalIgnoreCase));
                break;
            default:
                Error(FormatterArguments.Usage);
                return;
        }

        SaveSettings(settings => settings.WithFormatter(MergeFormatter(settings.Formatter, current, next)));
        Note(FormatterArguments.Format(_settings.Formatter, _formatter.Status()));
    }

    /// <summary>
    /// Applies the one change the operator made to a stored copy of the
    /// settings, which may differ from the session copy in other fields.
    /// </summary>
    private static FormatterSettings MergeFormatter(
        FormatterSettings stored,
        FormatterSettings before,
        FormatterSettings after)
    {
        var merged = stored;
        if (before.Enabled != after.Enabled)
        {
            merged = merged.WithEnabled(after.Enabled);
        }

        if (before.Scope != after.Scope)
        {
            merged = merged.WithScope(after.Scope);
        }

        if (before.LineEndings != after.LineEndings)
        {
            merged = merged.WithLineEndings(after.LineEndings);
        }

        if (before.ReportFailures != after.ReportFailures)
        {
            merged = merged.WithReportFailures(after.ReportFailures);
        }

        foreach (var entry in after.Entries)
        {
            var old = before.Entries.FirstOrDefault(item => item.Name == entry.Name);
            if (old is not null && old.Enabled != entry.Enabled)
            {
                merged = merged.WithEntryEnabled(entry.Name, entry.Enabled) ?? merged;
            }
        }

        return merged;
    }

    private void ChangeRules(string argument)
    {
        if (!RuleFileArguments.TryParse(argument, out var change, out var error))
        {
            Error(error);
            return;
        }

        if (change is null)
        {
            Note(RuleFileArguments.Format(_settings.RuleFiles));
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing rule files.");
            return;
        }

        SaveSettings(current => current.WithRuleFiles(change.Apply(current.RuleFiles)));
        ReloadPrompts();
        Note(RuleFileArguments.Format(_settings.RuleFiles));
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
        return PromptContext.Create(
            _workspace.Root,
            _settings.Provider.Value,
            _settings.Model,
            CurrentModeName(),
            _skills is null ? string.Empty : SkillGuidance.Render(_skills),
            _prompts.Instructions + (directories.Length == 0 ? string.Empty : "\n\n" + directories),
            sessionId: _sessionId,
            approval: _approval.Value,
            directories: directories,
            disabledTools: BuiltInToolSelection.Format(
                _settings.DisabledBuiltInTools.For(_planMode)));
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

    private void ReloadPrompts()
    {
        _promptResolution = ResolvePrompts();
        _prompts = _promptResolution.Prompts;
        ReplaceLiveSystem();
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
            useSummaryMaxTokens: writer.UseMaxTokens);
    }

    private async Task CompactForcedAsync(CompactionScope scope, CancellationToken cancellationToken)
    {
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
            CloseRecallWindow();
        }

        if (!NeedsCompaction(
                current,
                changed || _parentContextEstimated ? null : ShownUsage(),
                _contextAnchor))
        {
            return changed
                ? new CompactionOutcome([.. current], CompactionKind.Applied)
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
        CloseRecallWindow();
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

        if (outcome.Kind == CompactionKind.Applied)
        {
            // The retained tail can keep the anchored item, but the report
            // counted text that is now folded into the summary.
            _contextAnchor = null;
            var summary = string.IsNullOrWhiteSpace(outcome.Summary) ? null : outcome.Summary;
            var printSummary = ShouldPrintSummary(manual) && summary is not null;
            if (summary is not null)
            {
                // CommitArchive skips system messages, so the summary is
                // recorded here for fork, resume, and export to replay it.
                // The display setting decides only whether it is drawn.
                RecordSummaryInArchive(summary);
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
                ShowUsage(new TokenUsage(input, 0), ShownCumulative());
            }

            Note("Compacted context");
            Publish(new CompactionFinished(compactionId, "completed", summary, printSummary));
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
        CommitArchive(items);
        CheckpointSession();
    }

    private SessionDocument CreateDocument()
    {
        var (archiveSnapshot, archiveCount) = ArchiveSnapshotWithCount();
        var referencedMarkers = ReferencedImageMarkers(archiveSnapshot);
        if (ArchiveCount() != archiveCount)
        {
            archiveSnapshot = ArchiveSnapshot();
            referencedMarkers = ReferencedImageMarkers(archiveSnapshot);
        }

        var cache = Volatile.Read(ref _providerUsage).CacheSnapshot();
        return new SessionDocument
        {
            Id = _sessionId,
            Workspace = _workspace.Root,
            PlanMode = _planMode,
            Mode = _customMode,
            Access = _workspace.Access.Snapshot(),
            DisabledBuiltInTools = SessionMapper.WriteDisabledBuiltInTools(_settings.SessionDisabledBuiltInTools),
            CreatedUtc = _sessionCreatedUtc,
            Items = TranscriptCodec.Write(_turnActive ? CheckpointItems(_parentModelContext ?? _transcript) : _transcript),
            Archive = TranscriptCodec.Write(_turnActive ? CheckpointItems(archiveSnapshot) : archiveSnapshot),
            ImageMarkersTagged = true,
            Images =
            [
                .. SessionMapper.WriteImages(
                    ImageSnapshot().Values.Where(image => referencedMarkers.Contains(image.TrustedMarker))),
                .. _unavailableImages.Where(image => referencedMarkers.Contains(ImageMarkerText.Tag(image.Number)))
            ],
            Todos = SessionMapper.WriteTodos(_todos.Snapshot()),
            UserTurns = _ledger.UserTurns + (_turnActive ? 1 : 0),
            ModelCalls = _turnActive && _sharedBudget is not null ? _turnModelCallsBaseline + _sharedBudget.ModelCalls : _ledger.ModelCalls,
            ToolCalls = _turnActive && _sharedBudget is not null ? _turnToolCallsBaseline + _sharedBudget.ToolCalls : _ledger.ToolCalls,
            Usage = SessionMapper.WriteUsage(_turnActive ? ShownUsage() : _ledger.Usage),
            CumulativeUsage = SessionMapper.WriteUsage(_turnActive
                ? _parentTurnUsage is not null && (_ledger.ModelCalls == 0 || _ledger.CumulativeUsage is not null)
                    ? SessionLedger.Add(_ledger.CumulativeUsage, _parentTurnUsage) : null
                : _ledger.CumulativeUsage),
            CacheUsage = cache.Usage,
            CacheUsageSamples = cache.Samples,
            Children = _children.Snapshot().ToList(),
            Topic = CurrentTopic(),
            TopicSource = TopicSourceText(),
            Pursue = WritePursue()
        };
    }

    private void BeginNewSession()
    {
        ClearFailedRequestRetry();
        var nextSessionId = ClaimFreshSession();
        _workspace.Access.Clear();
        var hadSessionDisablement = _settings.SessionDisabledBuiltInTools.All().Count > 0;
        _settings = _settings.WithSessionDisabledBuiltInTools(new BuiltInToolDisablement());
        DiscardQueue();
        CancelAndClearSide(announce: true);
        ResetTopic(null, byOperator: false);
        Publish(new ImageHistoryInvalidated());
        _sessionId = nextSessionId;
        Volatile.Write(ref _providerUsage, new ProviderUsageLedger(_sessionId));
        Volatile.Write(ref _savedCacheUsage, null);
        _sessionCreatedUtc = DateTimeOffset.UtcNow;
        _transcript = [new ChatMessage(ChatRole.System, CurrentSystemText())];
        lock (_archiveGate)
        {
            _archive = [];
        }

        lock (_imagesGate)
        {
            _images.Clear();
            _nextImageNumber = 1;
        }
        _resourceTrimmer.Reset();
        _unavailableImages.Clear();
        _pendingImages.Clear();
        _draftImages.Clear();
        _children.Clear();
        ReleaseChildClients();
        _ledger.Clear();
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
        CancelAndClearSide(announce: true);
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
                CancelAndClearSide(announce: true);
                ApplyDocument(SessionFork.Create(
                    source,
                    ClaimFreshSession(),
                    _workspace.Root,
                    DateTimeOffset.UtcNow));
                _pursue = null;
                SeedWorkspaceDefaults();
                SaveSession();
                RefreshChrome();
                ShowUsage(_ledger.Usage, _ledger.CumulativeUsage);
                Publish(new HistoryReplayed(ArchiveSnapshot()));
                _publishedCacheUsage = null;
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

        var currentUsage = Volatile.Read(ref _providerUsage);
        var workspaceRoot = options.IncludeAllWorkspaces ? null : _workspace.Root;
        var report = SessionStatsCompiler.Compile(
            ReadStatsSessions(),
            DateTimeOffset.UtcNow,
            options.WindowDays,
            options.TopTools);
        Publish(new StatsReported(report, options.IncludeAllWorkspaces));

        IEnumerable<SessionDocument> ReadStatsSessions()
        {
            var currentListed = false;
            foreach (var (id, document) in _sessionStore.ReadForStats(workspaceRoot, options.WindowDays))
            {
                if (id == currentUsage.SessionId)
                {
                    currentListed = true;
                    var cache = currentUsage.CacheSnapshot();
                    document.CacheUsage = cache.Usage;
                    document.CacheUsageSamples = cache.Samples;
                }

                yield return document;
            }

            // A session not yet checkpointed has no stored document but may already have cache usage.
            if (!currentListed && currentUsage.CacheSnapshot().Usage is not null)
            {
                yield return CreateDocument();
            }
        }
    }

    private void ApplyDocument(SessionDocument document, bool preserveLiveCache = false)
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
        var items = TranscriptCodec.Read(document.Items);
        _settings = _settings.WithSessionDisabledBuiltInTools(
            SessionMapper.ReadDisabledBuiltInTools(document.DisabledBuiltInTools));
        _sessionId = document.Id!;
        if (preserveLiveCache)
        {
            Volatile.Write(ref _providerUsage, Volatile.Read(ref _providerUsage).NextTurn());
        }
        else
        {
            Volatile.Write(ref _providerUsage, new ProviderUsageLedger(_sessionId, document.CacheUsage, document.CacheUsageSamples));
            Volatile.Write(ref _savedCacheUsage, document.CacheUsage);
        }
        _sessionCreatedUtc = document.CreatedUtc ?? DateTimeOffset.UtcNow;
        ResetTopic(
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

        var imageNumbers = document.Images.Where(static image => image is not null)
            .Select(static image => image.Number)
            .ToHashSet();
        _transcript = document.ImageMarkersTagged
            ? items
            : ImageMarkerText.TagLegacy(items, imageNumbers);
        var archive = document.Archive is null
            ? null
            : TranscriptCodec.Read(document.Archive);
        lock (_archiveGate)
        {
            _archive = archive is null
                ? [.. _transcript]
                : document.ImageMarkersTagged
                    ? [.. archive]
                    : ImageMarkerText.TagLegacy(archive, imageNumbers);
        }
        lock (_imagesGate)
        {
            _images = new Dictionary<int, ImageAttachment>(
                _sessionStore.ReadImages(document.Images));
        }
        _resourceTrimmer.Reset();
        var availableImages = ImageSnapshot();
        _unavailableImages = document.Images
            .Where(image => image is not null
                && image.Number > 0
                && !availableImages.ContainsKey(image.Number))
            .ToList();
        _pendingImages.Clear();
        _draftImages.Clear();
        lock (_imagesGate)
        {
            _nextImageNumber = Math.Max(NextImageNumber(), (document.Children ?? [])
                .Where(child => child is not null).SelectMany(child => child.Images ?? []).Select(image => image.Number).DefaultIfEmpty(0).Max() + 1);
        }
        ReplaceLiveSystem();

        _todos.Clear();
        _todos.Replace(SessionMapper.ReadTodos(document.Todos));
        _pursue = ReadPursue(document.Pursue);
        _children = new ChildSessionStore(document.Children);
        _ledger.Restore(
            Math.Max(0, document.UserTurns),
            Math.Max(0, document.ModelCalls),
            Math.Max(0, document.ToolCalls),
            SessionMapper.ReadUsage(document.Usage),
            SessionMapper.ReadUsage(document.CumulativeUsage));
        _queue.Clear();
        BindReviewConversation();
        RebuildExecutors();
    }

    private void PresentResume()
    {
        RefreshChrome();
        ShowUsage(_ledger.Usage, _ledger.CumulativeUsage);
        Publish(new HistoryReplayed(ArchiveSnapshot()));
        _publishedCacheUsage = null;
        PublishCacheUsage();
        Note("Resumed  " + _sessionId);
        FlushModeNote();
        if (_unavailableImages.Count > 0)
        {
            Note(
                $"{_unavailableImages.Count} saved image attachment(s) unavailable; "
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
        || TranscriptCodec.HasConversation(ArchiveSnapshot());

    private void PublishToolEvent(SessionEvent value) => (_childPublish.Value ?? Publish)(value);

    private void RebuildExecutors()
    {
        ClearFailedRequestRetry();
        var approvalPrompt = new ChildApprovalPrompt(_approvals, () => _childOrigin.Value,
            PublishToolEvent, _operatorGate);
        var question = _questions;
        var reviewer = new ModelApprovalReviewer(
            ReviewerClient(),
            CurrentReviewSystemText(),
            ReviewerReasoning(),
            request => ApprovalReviewPrompt.UserText(
                request,
                CurrentPromptBinding(CurrentPromptContext().WithMode("review")),
                _prompts.ReviewUser),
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
            _external, _loadedPlugins, CreateImageDescriber(), _settings.DisabledBuiltInTools.Plan,
            McpPlanTools(), CreateResourceDescribers()).Definitions
            .Select(tool => tool.Name).Append(ViewImageTool.ToolName).ToHashSet(StringComparer.Ordinal);
        async ValueTask<ToolInvocationDecision> DecideAsync(ToolCall call, CancellationToken token)
        {
            await _approvalQueue.WaitAsync(token);
            var previous = _reviewContext.Conversation;
            try
            {
                token.ThrowIfCancellationRequested();
                if (_childOrigin.Value is not null && EffectiveChildPlanMode && !childPlanTools.Contains(call.Name))
                {
                    PublishToolEvent(new ApprovalDecisionReported(call.CallId, "policy", "deny", "parent_plan"));
                    return ToolInvocationDecision.Reject(new ToolOutput("This tool is outside the parent Plan ceiling.", ToolResultStatus.Failure));
                }
                if (_childConversation.Value is { } conversation)
                {
                    _reviewContext.Conversation = conversation();
                }
                // The default reviewer reuses the session client.
                _insideApprovalPolicy.Value = true;
                return await policy.DecideAsync(call, token);
            }
            finally
            {
                _reviewContext.Conversation = previous;
                _approvalQueue.Release();
            }
        }
        _childPolicy = DecideAsync;
        var imageDescriber = CreateImageDescriber();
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
                imageDescriber,
                _backgroundTasks,
                _settings.DisabledBuiltInTools.Work,
                McpWorkTools(),
                describers), planMode: false),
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
                imageDescriber,
                _settings.DisabledBuiltInTools.Plan,
                McpPlanTools(),
                describers), planMode: true),
            options,
            DecideAsync,
            HarnessExceptionMapper.MapAsync));
        var customExecutors = new Dictionary<string, (IToolExecutor, IMultimodalToolExecutor)>(StringComparer.Ordinal);
        foreach (var mode in _modes.Definitions)
        {
            var customText = new CallScreeningExecutor(new ToolExecutor(
                CreateCustomCatalog(mode, question, imageDescriber, describers),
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
    }

    // A mode that can change files draws plugin, external, and MCP tools from
    // the Work catalogs. Any other mode draws them from Plan, so a tool with a
    // Write + Workspace floor does not appear in a read-only mode. The Work
    // disabled list applies to every custom mode.
    private ToolCatalog CreateCustomCatalog(
        ModeDefinition mode, IUserPrompt question, ResourceDescriber? imageDescriber,
        IReadOnlyDictionary<ResourceKind, ResourceDescriber> describers)
    {
        var disabled = _settings.DisabledBuiltInTools.Work;
        var baseCatalog = mode.HasWriteTools
            ? WorkspaceCatalog.CreateWork(_workspace, _todos, question, _plugins, _skills, _external,
                _settings.BashTimeoutSeconds, _loadedPlugins, imageDescriber, _backgroundTasks, disabled, McpWorkTools(), describers)
            : WorkspaceCatalog.CreatePlan(_workspace, _todos, question, _plugins, _skills, _external,
                _loadedPlugins, imageDescriber, disabled, McpPlanTools(), describers);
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
        if (_multimodalClient is null)
        {
            return [];
        }

        var tools = new List<IMultimodalTool>(
            _plugins.CreateMultimodalTools(
                _workspace,
                _todos,
                prompt,
                catalog));
        tools.AddRange(catalog == HostToolCatalog.Plan
            ? _mcp.PlanMultimodalTools
            : _mcp.WorkMultimodalTools);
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

        // Text-only turns return before this, so view_image stays off that catalog.
        tools.AddRange(ViewImageTool.ForSession(_workspace, sessionAcceptsImages: true));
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
        _hooks = new PluginHookPipeline(_loadedPlugins.Hooks, Note, _loadedPlugins.RawHooks);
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
                    token),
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

    private IChatClient ReviewerClient()
    {
        if (!_settings.ApprovalModel.Enabled)
        {
            ReleaseApprovalClient();
            _clientView.ReleaseReview();
            return _client;
        }

        EnsureApprovalClient();
        return _approvalClient!;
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
        return _settings.ApprovalModel.ThinkingEffort.ToReasoningOptions(model);
    }

    private void EnsureApprovalClient()
    {
        var key = ApprovalClientKey(_settings.ApprovalModel);
        if (_approvalClient is not null && _approvalClientKey == key)
        {
            return;
        }

        if (!TryPrepareReviewerClient(_settings.ApprovalModel, out var client, out var error)
            || client is null)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? "The approval model could not be created."
                    : error);
        }

        ReleaseApprovalClient();
        _approvalClient = client;
        _approvalClientKey = key;
        _clientView.ReleaseReview();
    }

    private void ReleaseApprovalClient()
    {
        if (_approvalClient is null)
        {
            return;
        }

        if (!ReferenceEquals(_approvalClient, _client))
        {
            DisposeClient(_approvalClient);
        }

        _approvalClient = null;
        _approvalClientKey = null;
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
            && _extendedClient is not null
            && _extendedClientKey != ApprovalClientKey(_settings.ExtendedApproval.Reviewer))
        {
            ReleaseExtendedClient();
        }

        if (!_settings.ApprovalModel.Enabled)
        {
            return;
        }

        var key = ApprovalClientKey(_settings.ApprovalModel);
        if (_approvalClient is not null && _approvalClientKey == key)
        {
            return;
        }

        ReleaseApprovalClient();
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
            ReleaseExtendedClient();
            return null;
        }

        var reviewer = extended.Reviewer;
        var key = ApprovalClientKey(reviewer);
        if (_extendedClient is null || _extendedClientKey != key)
        {
            if (!TryPrepareReviewerClient(reviewer, out var client, out var error) || client is null)
            {
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(error)
                        ? "The extended approval model could not be created."
                        : error);
            }

            ReleaseExtendedClient();
            _extendedClient = client;
            _extendedClientKey = key;
        }

        var model = _settings.Catalog.GetModel(new ProviderName(reviewer.Provider!), reviewer.Model!);
        var context = CurrentPromptContext().WithMode("review");
        var system = ApplyPluginPrompt(_prompts.ComposeReviewExtended(context, _placeholders), "review");
        return new ExtendedApprovalReviewer(
            new ModelApprovalReviewer(
                _extendedClient,
                system,
                reviewer.ThinkingEffort.ToReasoningOptions(model),
                request => ExtendedApprovalPrompt.UserText(
                    request,
                    CurrentPromptBinding(CurrentPromptContext().WithMode("review")),
                    _prompts.ReviewExtendedUser),
                _settings.ApprovalRetry.ToOptions(),
                "The extended approval reviewer"),
            extended.Trigger,
            extended.IncludePrimaryReview);
    }

    private void ReleaseExtendedClient()
    {
        if (_extendedClient is null)
        {
            return;
        }

        if (!ReferenceEquals(_extendedClient, _client)
            && !ReferenceEquals(_extendedClient, _approvalClient))
        {
            DisposeClient(_extendedClient);
        }

        _extendedClient = null;
        _extendedClientKey = null;
    }

    private void ChangeCompactionModel(CompactionModelArguments.Request request)
    {
        if (request.Show)
        {
            Note(_settings.CompactionModel.Describe());
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing the compaction model.");
            return;
        }

        var selection = request.Selection ?? string.Empty;
        var selectionOnly = TakeSideModelSelectionFlag(ref selection);
        CompactionModelSettings next;
        if (request.Enabled is bool enabled)
        {
            if (enabled && !_settings.CompactionModel.HasSelection)
            {
                Error("Set a compaction model before turning it on.");
                return;
            }

            next = enabled
                ? _settings.CompactionModel.EnabledCopy()
                : _settings.CompactionModel.DisabledCopy();
        }
        else if (!TrySelectCompactionModel(selection, !selectionOnly || _settings.CompactionModel.Enabled, out next, out var selectError))
        {
            Error(selectError);
            return;
        }

        if (!TryPrepareCompactionClient(next, out var client, out var prepareError))
        {
            Error(prepareError);
            return;
        }

        // A launch gear or slot is process-only. This command changes the
        // switch or the selection, so the saved gear stays whatever
        // config.json held, and so do the saved slots while the model is the same.
        var saved = _persisted.CompactionModel;
        var sameModel = string.Equals(next.Provider, saved.Provider, StringComparison.Ordinal)
            && string.Equals(next.Model, saved.Model, StringComparison.Ordinal);
        var persistedNext = sameModel
            ? next.WithTuningFrom(saved)
            : next.WithThinkingEffort(saved.ThinkingEffort);
        if (selectionOnly)
        {
            persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
        }

        HarnessSettings updated;
        HarnessSettings persisted;
        try
        {
            updated = _settings.WithCompactionModel(next);
            persisted = _persisted.WithCompactionModel(persistedNext);
        }
        catch (InvalidOperationException exception)
        {
            if (client is not null && !ReferenceEquals(client, _client))
            {
                DisposeClient(client);
            }

            Error(exception.Message);
            return;
        }

        _settings = updated;
        _persisted = persisted;
        _settingsStore.Save(_persisted);
        ReplaceCompactionClient(next, client);
        RefreshSlashCommands();
        RefreshChrome();
        Note(next.Describe());
    }

    private void ChangeCompactionSummary(string argument)
    {
        var automatic = CompactionSummaryArguments.IsAutomaticCommand(argument);
        if (!CompactionSummaryArguments.TryParse(argument, automatic, out var request, out var error))
        {
            Error(error);
            return;
        }

        var enabled = request.Enabled ?? !(request.Automatic
            ? _settings.ShowAutomaticCompactionSummary
            : _settings.ShowCompactionSummary);
        SaveSettings(current => request.Automatic
            ? current.WithShowAutomaticCompactionSummary(enabled)
            : current.WithShowCompactionSummary(enabled));
        Note(request.Automatic
            ? "Automatic compaction summary  " + (enabled ? "On" : "Off")
            : "Compaction summary  " + (enabled ? "On" : "Off"));
    }

    private void ChangeMicroCompaction(bool? enabled)
    {
        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing microcompaction.");
            return;
        }

        var next = enabled ?? !_settings.MicroCompaction.Enabled;
        SaveSettings(current => current.WithMicroCompaction(current.MicroCompaction.WithEnabled(next)));
        PublishOptions();
        Note("Microcompaction  " + (next ? "On" : "Off"));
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

    private void ChangeResourceTrim(string? argument)
    {
        if (!ResourceTrimArguments.TryParse(argument, out var request, out var error))
        {
            Error(error);
            return;
        }

        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before trimming resources.");
            return;
        }

        if (request.Enabled is bool enabled)
        {
            SaveSettings(current => current.WithResourceTrim(current.ResourceTrim.WithEnabled(enabled)));
            Note("Resource trim  " + (enabled ? "On" : "Off"));
            return;
        }

        var settings = _settings.EffectiveResourceTrim;
        var result = _resourceTrimmer.Trim(
            _transcript,
            ImageSnapshot(),
            request.Keep ?? settings.KeepRecent,
            settings.IncludeUserResources);
        Note(result.Resources == 0
            ? "No resources to trim"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Left {result.Resources} resource(s), {result.Bytes / 1024.0 / 1024.0:0.0} MiB, out of model requests"));
    }

    private void ChangeCompactionThinking(CompactionThinkingArguments.Request request)
    {
        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing the compaction model.");
            return;
        }

        var compaction = _settings.CompactionModel;
        if (!compaction.HasSelection)
        {
            Error("Set a compaction model before changing its thinking gear.");
            return;
        }

        ModelSettings model;
        try
        {
            model = _settings.Catalog.GetModel(
                new ProviderName(compaction.Provider!),
                compaction.Model!);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            Error(exception.Message);
            return;
        }

        if (!model.Thinking)
        {
            Error("The compaction model does not support thinking.");
            return;
        }

        var selection = compaction.ThinkingEffort;
        if (request.Effort is null)
        {
            selection = ThinkingSelection.Next(selection, model);
        }
        else
        {
            ThinkingSelection parsed;
            try
            {
                parsed = ThinkingSelection.Parse(request.Effort);
            }
            catch (ArgumentException exception)
            {
                Error(exception.Message);
                return;
            }

            if (parsed == ThinkingSelection.Off && !model.ThinkingCanDisable)
            {
                Error("The compaction model cannot disable thinking.");
                return;
            }

            if (parsed != ThinkingSelection.Default
                && parsed != ThinkingSelection.Off
                && !model.AllowsEffort(parsed.Value))
            {
                Error(
                    $"Thinking effort '{parsed.Value}' is not available for the compaction model.");
                return;
            }

            selection = parsed;
        }

        SaveSettings(current => current.WithCompactionModel(
            current.CompactionModel.WithThinkingEffort(selection)));
        _compactor = CreateCompactor(CompactionReasoning());
        RefreshSlashCommands();
        RefreshChrome();
        Note("Compaction thinking  " + ThinkingLabel.For(selection));
    }

    /// <summary>
    /// Shows or changes a resource description model. The image model backs
    /// <c>describe_image</c>, the audio model <c>describe_audio</c>, the video model
    /// <c>describe_video</c>, and the document model <c>describe_document</c>.
    /// </summary>
    private void ChangeResourceModel(string? argument)
    {
        if (!ResourceModelArguments.TryParse(argument, out var request, out var parseError))
        {
            Error(parseError);
            return;
        }

        if (request.Action == ResourceModelArguments.Action.List)
        {
            foreach (var kind in ResourceKinds.All)
            {
                Note(_settings.ResourceModels.For(kind).Describe(kind));
            }

            return;
        }

        var current = _settings.ResourceModels.For(request.Kind);
        if (request.Action == ResourceModelArguments.Action.Show)
        {
            Note(current.Describe(request.Kind));
            return;
        }

        var noun = ResourceKinds.Word(request.Kind) + " model";
        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing the " + noun + ".");
            return;
        }

        var selectionOnly = false;
        ResourceModelSettings next;
        switch (request.Action)
        {
            case ResourceModelArguments.Action.Switch:
                if (request.Enabled && !current.HasSelection)
                {
                    Error("Set the " + noun + " before turning it on.");
                    return;
                }

                next = request.Enabled ? current.EnabledCopy() : current.DisabledCopy();
                break;
            case ResourceModelArguments.Action.Model:
                var selection = request.Value!;
                selectionOnly = TakeSideModelSelectionFlag(ref selection);
                if (!TrySelectResourceModel(request.Kind, current, selection, !selectionOnly || current.Enabled, out next))
                {
                    return;
                }

                break;
            case ResourceModelArguments.Action.Thinking:
                if (!TryResourceCatalogModel(current, noun, out var thinkingModel)
                    || !TrySelectThinking(thinkingModel, current.ThinkingEffort, request.Value, noun, out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (!TryResourceCatalogModel(current, noun, out var slotModel)
                    || !TrySelectSlot(
                        request.Slot,
                        slotModel,
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        noun,
                        out var selected))
                {
                    return;
                }

                next = request.Slot.Slot switch
                {
                    SideModelSlot.ServiceTier => current.WithServiceTier(selected.Token),
                    SideModelSlot.Speed => current.WithSpeed(selected.Token),
                    _ => current.WithContextWindow(selected.Window)
                };
                break;
        }

        var saved = _persisted.ResourceModels.For(request.Kind);
        var sameModel = string.Equals(saved.Provider, next.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, next.Model, StringComparison.Ordinal);
        var persisted = _persisted;
        HarnessSettings updated;
        try
        {
            updated = _settings.WithResourceModel(request.Kind, next);
            if (request.Action is ResourceModelArguments.Action.Switch or ResourceModelArguments.Action.Model)
            {
                // A launch gear or slot stays process-only. Saved slots belong to the saved model.
                var persistedNext = sameModel ? next.WithTuningFrom(saved) : next.WithThinkingEffort(saved.ThinkingEffort);
                if (selectionOnly)
                {
                    persistedNext = saved.Enabled ? persistedNext.EnabledCopy() : persistedNext.DisabledCopy();
                }

                persisted = _persisted.WithResourceModel(request.Kind, persistedNext);
            }
            else if (sameModel)
            {
                // A launch selection of another model keeps this tuning process-only.
                persisted = _persisted.WithResourceModel(request.Kind, saved.WithTuningFrom(next));
            }
        }
        catch (InvalidOperationException exception)
        {
            Error(exception.Message);
            return;
        }

        _settings = updated;
        if (!ReferenceEquals(persisted, _persisted))
        {
            _persisted = persisted;
            _settingsStore.Save(_persisted);
        }

        // The describer and its client were built for the previous model.
        ReleaseDescriptionClient(request.Kind);
        RebuildExecutors();

        RefreshSlashCommands();
        RefreshChrome();
        Note(next.Describe(request.Kind));
    }

    private bool TrySelectResourceModel(
        ResourceKind kind,
        ResourceModelSettings current,
        string selectionText,
        bool enabled,
        out ResourceModelSettings next)
    {
        next = current;
        var currentProvider = current.Provider is string stored ? new ProviderName(stored) : _settings.Provider;
        if (!ModelSelection.TryResolve(_settings.Catalog, currentProvider, selectionText, out var selection, out var error)
            || selection is null)
        {
            Error((error ?? string.Empty).Replace("/model", "/describe " + ResourceKinds.Word(kind) + " model", StringComparison.Ordinal));
            return false;
        }

        var model = _settings.Catalog.GetModel(selection.Provider, selection.Model);
        if (!ResourceKinds.Accepts(model, kind))
        {
            Error($"{ResourceKinds.Title(kind)} model '{selection.Model}' does not accept {ResourceKinds.Word(kind)} input. "
                + $"Set {ResourceKinds.InputFlag(kind)} on that model in providers.json.");
            return false;
        }

        // A stored gear stays; a tier, speed, or context budget belongs to the stored model only.
        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        next = new ResourceModelSettings(
            enabled,
            selection.Provider.Value,
            selection.Model,
            current.ThinkingEffort,
            sameModel ? current.ServiceTier : null,
            sameModel ? current.Speed : null,
            sameModel ? current.ContextWindow : null);
        return true;
    }

    private bool TryResourceCatalogModel(ResourceModelSettings resource, string noun, out ModelSettings model)
    {
        model = null!;
        if (!resource.HasSelection)
        {
            Error("Set the " + noun + " before changing it.");
            return false;
        }

        try
        {
            model = _settings.Catalog.GetModel(new ProviderName(resource.Provider!), resource.Model!);
            return true;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            Error(exception.Message);
            return false;
        }
    }

    /// <summary>
    /// Resolves a side model's thinking command: a bare word cycles the gear,
    /// a value must be one the model allows.
    /// </summary>
    private bool TrySelectThinking(
        ModelSettings model,
        ThinkingSelection current,
        string? effort,
        string noun,
        out ThinkingSelection selection)
    {
        selection = current;
        if (!model.Thinking)
        {
            Error("The " + noun + " does not support thinking.");
            return false;
        }

        if (effort is null)
        {
            selection = ThinkingSelection.Next(current, model);
            return true;
        }

        ThinkingSelection parsed;
        try
        {
            parsed = ThinkingSelection.Parse(effort);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return false;
        }

        if (parsed == ThinkingSelection.Off && !model.ThinkingCanDisable)
        {
            Error("The " + noun + " cannot disable thinking.");
            return false;
        }

        if (parsed != ThinkingSelection.Default
            && parsed != ThinkingSelection.Off
            && !model.AllowsEffort(parsed.Value))
        {
            Error($"Thinking effort '{parsed.Value}' is not available for the {noun}.");
            return false;
        }

        selection = parsed;
        return true;
    }

    internal Task TopicTask
    {
        get
        {
            lock (_topicGate)
            {
                return _topicTask ?? Task.CompletedTask;
            }
        }
    }

    private string? CurrentTopic()
    {
        lock (_topicGate)
        {
            return _topic;
        }
    }

    private string? TopicSourceText()
    {
        lock (_topicGate)
        {
            return _topic is null ? null : _topicByOperator ? "operator" : "model";
        }
    }

    private void CancelTopic()
    {
        bool running;
        lock (_topicGate)
        {
            running = _topicSource is not null;
            _topicGeneration++;
            _topicSource?.Cancel();
            _topicSource?.Dispose();
            _topicSource = null;
        }

        if (running)
        {
            SetTopicActivity(naming: false);
        }
    }

    private void ResetTopic(string? topic, bool byOperator, bool attempted = false)
    {
        CancelTopic();
        lock (_topicGate)
        {
            _topic = topic;
            _topicByOperator = topic is not null && byOperator;
            _topicAttempted = attempted;
        }
    }

    /// <summary>
    /// Names the session once, after the first completed turn of this process
    /// that finds it unnamed, while topic naming is on. It runs beside the
    /// session and never blocks a turn. An existing topic is kept, and a
    /// failed attempt is not retried, while an unclear one is asked again after
    /// the next completed turn; <c>/topic regenerate</c> always asks.
    /// </summary>
    private void StartTopicIfNeeded()
    {
        if (!_settings.TopicModel.Enabled)
        {
            return;
        }

        lock (_topicGate)
        {
            if (_topic is not null || _topicAttempted || _topicSource is not null)
            {
                return;
            }

            _topicAttempted = true;
        }

        StartTopic(announce: false);
    }

    private void StartTopic(bool announce)
    {
        var conversation = CompactionText.Conversation(TranscriptExport.ConversationItems(ArchiveSnapshot()));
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

        var system = PromptBinder.Apply(_prompts.Topic, CurrentPromptContext().WithMode("topic"), _placeholders);
        var request = new ChatRequest(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, TopicNamingPrompt.UserText(conversation))],
            [],
            _settings.TopicModel.ThinkingEffort.ToReasoningOptions(selected.ActiveModel));
        CancellationTokenSource source;
        long generation;
        lock (_topicGate)
        {
            _topicSource?.Cancel();
            _topicSource?.Dispose();
            source = new CancellationTokenSource();
            _topicSource = source;
            generation = ++_topicGeneration;
            // The topic belongs to the session, so what naming writes goes to
            // every client and fails no request, like a turn or a side question.
            var capture = _inputCapture.Value;
            _inputCapture.Value = null;
            try
            {
                using (BeginOrigin(null))
                {
                    _topicTask = Task.Run(() => RunTopicAsync(selected, request, generation, announce, source.Token));
                }
            }
            finally
            {
                _inputCapture.Value = capture;
            }

            SetTopicActivity(naming: true);
        }
    }

    private async Task RunTopicAsync(
        HarnessSettings selected,
        ChatRequest request,
        long generation,
        bool announce,
        CancellationToken cancellationToken)
    {
        ChatResponse response;
        IStreamingChatClient? client = null;
        var owned = false;
        try
        {
            // A separate client, like a side question: the next turn may start
            // on the session client while naming still runs. It keeps the
            // model's own output cap, because reasoning tokens count against it.
            client = CreateClient(selected, auxiliary: true);
            owned = !ReferenceEquals(client, _client);
            var assembler = new ChatStreamAssembler();
            await foreach (var streamEvent in client.StreamAsync(request, cancellationToken))
            {
                assembler.Apply(streamEvent);
            }

            response = assembler.ToResponse();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled by a new conversation, a resume, a manual topic, or close.
            // That path already cleared the progress row and the running request.
            return;
        }
        catch (Exception exception)
        {
            // A provider timeout also arrives as a cancellation, but not ours: it is a failure.
            FinishTopic(generation, null, "Topic naming failed: " + FailureText(exception));
            return;
        }
        finally
        {
            if (owned)
            {
                DisposeClient(client);
            }
        }

        // Outside the request's try: a save that fails here is not a naming failure.
        var read = SideQuestion.TryReadAnswer(response, out var answer, out var ignoredToolCall);
        var topic = SessionTopic.Normalize(answer);
        // The prompt answers this when the intent is unclear; the session stays unnamed.
        if (string.Equals(topic, SessionTopic.Unclear, StringComparison.OrdinalIgnoreCase))
        {
            FinishTopic(
                generation,
                null,
                announce ? "The topic model could not tell what the session is about." : null,
                retryLater: true);
            return;
        }

        FinishTopic(generation, topic, topic is null ? TopicFailure(response, read, ignoredToolCall) : null);
    }

    private static string FailureText(Exception exception) => exception switch
    {
        OperationCanceledException => "the model request timed out.",
        _ when string.IsNullOrWhiteSpace(exception.Message) => "the model request failed.",
        _ => exception.Message
    };

    /// <summary>
    /// Says why a topic reply had no usable text, so a retry can change
    /// something: a reply cut at the output cap, a tool call, or an empty reply.
    /// </summary>
    private static string TopicFailure(ChatResponse response, bool read, bool ignoredToolCall)
    {
        if (ignoredToolCall)
        {
            return "Topic naming failed: the topic model asked for a tool instead of naming the session.";
        }

        var cut = response.Candidates.Count > 0
            && response.Candidates[0].FinishReason == FinishReason.Length;
        if (cut && !read)
        {
            return "Topic naming failed: the reply was cut at the model's output limit before any text. "
                + "Lower /topic thinking or choose another /topic model.";
        }

        return "Topic naming failed: the topic model returned no text.";
    }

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

    private void FinishTopic(long generation, string? topic, string? error, bool retryLater = false)
    {
        lock (_topicGate)
        {
            if (generation != _topicGeneration)
            {
                return;
            }

            _topicSource?.Dispose();
            _topicSource = null;
            if (topic is not null)
            {
                _topic = topic;
                _topicByOperator = false;
            }

            // A greeting has nothing to name yet, so the next completed turn asks again.
            // A failed or cut reply is not retried on its own.
            if (retryLater)
            {
                _topicAttempted = false;
            }
        }

        // Idle goes out last, so a client that reads the snapshot on Idle
        // already sees the saved topic and the note.
        try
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
        finally
        {
            SetTopicActivity(naming: false);
        }
    }

    /// <summary>
    /// <c>/title &lt;text&gt;</c> always names the session. It is not a bare
    /// <c>/topic</c>, where words such as clear or on would be read as switches.
    /// </summary>
    private void ChangeTitle(string argument)
    {
        if (_turnActive || _compacting)
        {
            RefuseCommand("/title");
            return;
        }

        if (SessionTopic.Normalize(argument) is null)
        {
            Error("Use /title <text>.");
            return;
        }

        ChangeTopic("set " + argument);
    }

    /// <summary>
    /// Shows, sets, clears, or regenerates the session topic, or configures
    /// topic naming: <c>on</c>, <c>off</c>, <c>model</c>, <c>thinking</c>,
    /// <c>tier</c>, <c>speed</c>, and <c>context</c>.
    /// </summary>
    private void ChangeTopic(string? argument)
    {
        if (!TopicArguments.TryParse(argument, out var request, out var parseError))
        {
            Error(parseError);
            return;
        }

        switch (request.Action)
        {
            case TopicArguments.Action.Show:
                Note("Topic  " + (CurrentTopic() ?? "not set"));
                Note(_settings.TopicModel.Describe());
                return;
            case TopicArguments.Action.Set:
                ResetTopic(SessionTopic.Normalize(request.Value), byOperator: true);
                SaveTopicChange();
                Note("Topic  " + CurrentTopic());
                return;
            case TopicArguments.Action.Clear:
                ResetTopic(null, byOperator: false);
                lock (_topicGate)
                {
                    // The operator removed the name on purpose; do not name it again unasked.
                    _topicAttempted = true;
                }

                SaveTopicChange();
                Note("Topic  not set");
                return;
            case TopicArguments.Action.Regenerate:
                if (!_settings.TopicModel.Enabled)
                {
                    Error("Turn topic naming on with /topic on before regenerating.");
                    return;
                }

                lock (_topicGate)
                {
                    _topicByOperator = false;
                }

                StartTopic(announce: true);
                return;
        }

        ChangeTopicModel(request);
    }

    private void SaveTopicChange()
    {
        if (HasConversation())
        {
            SaveSession();
        }

        RefreshChrome();
    }

    private void ChangeTopicModel(TopicArguments.Request request)
    {
        var current = _settings.TopicModel;
        TopicModelSettings next;
        switch (request.Action)
        {
            case TopicArguments.Action.Switch:
                next = current.WithEnabled(request.Enabled);
                break;
            case TopicArguments.Action.Resume:
                next = current.WithNameOnResume(request.Enabled);
                break;
            case TopicArguments.Action.Model:
                if (request.Value is null)
                {
                    next = current.WithModel(null, null);
                    break;
                }

                if (!ModelSelection.TryResolve(
                        _settings.Catalog,
                        current.Provider is string stored ? new ProviderName(stored) : _settings.Provider,
                        request.Value,
                        out var selection,
                        out var error)
                    || selection is null)
                {
                    Error((error ?? string.Empty).Replace("/model", "/topic model", StringComparison.Ordinal));
                    return;
                }

                next = current.WithModel(selection.Provider.Value, selection.Model);
                break;
            case TopicArguments.Action.Thinking:
                if (!TrySelectThinking(TopicCatalogModel(), current.ThinkingEffort, request.Value, "topic model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (current.UsesSessionModel)
                {
                    Error("The topic model uses the session model and its /tier, /speed, and /context choice. "
                        + "Select its own model with /topic model <provider model> first.");
                    return;
                }

                if (!TrySelectSlot(
                        request.Slot,
                        TopicCatalogModel(),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "topic model",
                        out var selected))
                {
                    return;
                }

                next = request.Slot.Slot switch
                {
                    SideModelSlot.ServiceTier => current.WithServiceTier(selected.Token),
                    SideModelSlot.Speed => current.WithSpeed(selected.Token),
                    _ => current.WithContextWindow(selected.Window)
                };
                break;
        }

        var saved = _persisted.TopicModel;
        var persistedNext = request.Action switch
        {
            TopicArguments.Action.Switch => saved.WithEnabled(next.Enabled),
            TopicArguments.Action.Resume => saved.WithNameOnResume(next.NameOnResume),
            TopicArguments.Action.Model => saved.WithModel(next.Provider, next.Model),
            TopicArguments.Action.Thinking => saved.WithThinkingEffort(next.ThinkingEffort),
            _ when saved.Provider != current.Provider || saved.Model != current.Model => saved,
            _ => request.Slot.Slot switch
            {
                SideModelSlot.ServiceTier => saved.WithServiceTier(next.ServiceTier),
                SideModelSlot.Speed => saved.WithSpeed(next.Speed),
                _ => saved.WithContextWindow(next.ContextWindow)
            }
        };

        try
        {
            var updated = _settings.WithTopicModel(next);
            if (persistedNext != saved)
            {
                var persisted = _persisted.WithTopicModel(persistedNext);
                _settingsStore.Save(persisted);
                _persisted = persisted;
            }

            _settings = updated;
        }
        catch (InvalidOperationException exception)
        {
            Error(exception.Message);
            return;
        }

        if (!next.Enabled)
        {
            CancelTopic();
        }

        RefreshSlashCommands();
        PublishOptions();
        Note(next.Describe());
    }

    /// <summary>The catalog entry the topic request uses: its own model, or the session model.</summary>
    private ModelSettings TopicCatalogModel()
    {
        var topic = _settings.TopicModel;
        return topic.UsesSessionModel
            ? _settings.ActiveModel
            : _settings.Catalog.GetModel(new ProviderName(topic.Provider!), topic.Model!);
    }

    private void ChangeCompactionSlot(ApprovalSlotArguments.Request request)
    {
        var label = SlotLabel(request.Slot);
        if (_turnActive || _compactSource is not null)
        {
            Error("Finish the current turn before changing the compaction model " + label.ToLowerInvariant() + ".");
            return;
        }

        var compaction = _settings.CompactionModel;
        if (!compaction.HasSelection)
        {
            Error("Set a compaction model before changing its " + label.ToLowerInvariant() + ".");
            return;
        }

        ModelSettings model;
        try
        {
            model = _settings.Catalog.GetModel(
                new ProviderName(compaction.Provider!),
                compaction.Model!);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or ArgumentException)
        {
            Error(exception.Message);
            return;
        }

        if (!TrySelectSlot(
                request,
                model,
                compaction.ServiceTier,
                compaction.Speed,
                compaction.ContextWindow,
                "compaction model",
                out var selected))
        {
            return;
        }

        CompactionModelSettings Apply(CompactionModelSettings value) => request.Slot switch
        {
            SideModelSlot.ServiceTier => value.WithServiceTier(selected.Token),
            SideModelSlot.Speed => value.WithSpeed(selected.Token),
            _ => value.WithContextWindow(selected.Window)
        };

        _settings = _settings.WithCompactionModel(Apply(compaction));
        // A launch selection of another model keeps this slot process-only.
        var saved = _persisted.CompactionModel;
        if (string.Equals(saved.Provider, compaction.Provider, StringComparison.Ordinal)
            && string.Equals(saved.Model, compaction.Model, StringComparison.Ordinal))
        {
            _persisted = _persisted.WithCompactionModel(Apply(saved));
            _settingsStore.Save(_persisted);
        }

        if (compaction.Enabled)
        {
            EnsureCompactionClient();
        }

        RefreshSlashCommands();
        RefreshChrome();
        Note("Compaction " + SlotNote(request.Slot, selected));
    }

    private bool TrySelectCompactionModel(
        string selectionText,
        bool enabled,
        out CompactionModelSettings settings,
        out string error)
    {
        settings = CompactionModelSettings.Off;
        var currentProvider = _settings.CompactionModel.Provider is string stored
            ? new ProviderName(stored)
            : _settings.Provider;
        if (!ModelSelection.TryResolve(
                _settings.Catalog,
                currentProvider,
                selectionText,
                out var selection,
                out error)
            || selection is null)
        {
            error = (error ?? string.Empty).Replace(
                "/model",
                "/compact model",
                StringComparison.Ordinal);
            return false;
        }

        var current = _settings.CompactionModel;
        var sameModel = string.Equals(current.Provider, selection.Provider.Value, StringComparison.Ordinal)
            && string.Equals(current.Model, selection.Model, StringComparison.Ordinal);
        settings = new CompactionModelSettings(
            enabled,
            selection.Provider.Value,
            selection.Model,
            current.ThinkingEffort,
            sameModel ? current.ServiceTier : null,
            sameModel ? current.Speed : null,
            sameModel ? current.ContextWindow : null);
        error = string.Empty;
        return true;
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
        return CreateClient(selected.WithOutputTokenCap(LimitsFor(host).SummaryOutputCap()), auxiliary: true);
    }

    private IStreamingChatClient CreateSummaryClient(HarnessSettings selected) =>
        CreateClient(selected.WithOutputTokenCap(LimitsFor(selected).SummaryOutputCap()), auxiliary: true);

    private void ReplaceCompactionClient(CompactionModelSettings settings, IStreamingChatClient? client)
    {
        ReleaseCompactionClient();
        if (client is null)
        {
            _compactor = CreateCompactor();
            return;
        }

        _compactionClient = client;
        _compactionClientKey = CompactionClientKey(settings);
        _compactor = CreateCompactor(CompactionReasoning());
    }

    [MemberNotNull(nameof(_compactor))]
    private void BindCompactor()
    {
        ReleaseCompactionClient();
        if (!_settings.CompactionModel.Enabled)
        {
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

        _compactionClient = client;
        _compactionClientKey = CompactionClientKey(_settings.CompactionModel);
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
        if (_compactionClient is not null && _compactionClientKey == key)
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
        if (_compactionClient is not null && _compactionClientKey == key)
        {
            return;
        }

        var client = CreateSummaryClient(_settings);
        ReleaseCompactionClient();
        _compactionClient = client;
        _compactionClientKey = key;
        _compactor = CreateCompactor();
    }

    private string SessionSummaryClientKey() =>
        "session\n"
        + _settings.Provider.Value
        + "\n" + _settings.Model
        + "\n" + _settings.ServiceTier
        + "\n" + _settings.Speed
        + "\n" + CurrentLimits().SummaryOutputCap();

    private void ReleaseCompactionClient()
    {
        if (_compactionClient is null)
        {
            return;
        }

        if (!ReferenceEquals(_compactionClient, _client))
        {
            DisposeClient(_compactionClient);
        }

        _compactionClient = null;
        _compactionClientKey = null;
    }

    private IChatClient ResolveSummaryClient()
    {
        EnsureCompactionClient();
        return _compactionClient
            ?? throw new InvalidOperationException("The summary client could not be created.");
    }

    private IStreamingChatClient OpenSideCompactionClient(
        IStreamingChatClient answerClient,
        out bool owned)
    {
        var client = _settings.CompactionModel.Enabled
            ? CreateCompactionClient(_settings.CompactionModel)
            : CreateSummaryClient(_settings);
        owned = !ReferenceEquals(client, _client)
            && !ReferenceEquals(client, _compactionClient)
            && !ReferenceEquals(client, answerClient);
        return client;
    }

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
        return _settings.CompactionModel.ThinkingEffort.ToReasoningOptions(model);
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

    private string? CompactionModelStatus()
    {
        var compaction = _settings.CompactionModel;
        if (!compaction.Enabled || !compaction.HasSelection)
        {
            return null;
        }

        var text = compaction.Provider + " / " + compaction.Model;
        try
        {
            var model = _settings.Catalog.GetModel(
                new ProviderName(compaction.Provider!),
                compaction.Model!);
            var thinking = ThinkingStatus.For(model, compaction.ThinkingEffort);
            if (thinking.Length > 0 && thinking != "Think Default")
            {
                text += "  ·  " + thinking;
            }

            var selected = _settings.ForCompaction(compaction);
            foreach (var slot in new[]
                     {
                         CatalogSlotStatus.For("Tier", selected.ServiceTier),
                         CatalogSlotStatus.For("Speed", selected.Speed),
                         ContextStatus(compaction.ContextWindow)
                     })
            {
                if (slot.Length > 0)
                {
                    text += "  ·  " + slot;
                }
            }
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return text;
        }

        return text;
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

    private string ReviewerThinkingStatus(ApprovalModelSettings reviewer)
    {
        var model = _settings.Catalog.GetModel(
            new ProviderName(reviewer.Provider!),
            reviewer.Model!);
        return ThinkingStatus.For(model, reviewer.ThinkingEffort);
    }

    /// <summary>
    /// Provider and model, plus the effective tier and speed when either is set.
    /// </summary>
    private string ReviewerStatus(ApprovalModelSettings reviewer)
    {
        var text = reviewer.Provider + " / " + reviewer.Model;
        var selected = _settings.ForReviewer(reviewer);
        foreach (var slot in new[]
                 {
                     CatalogSlotStatus.For("Tier", selected.ServiceTier),
                     CatalogSlotStatus.For("Speed", selected.Speed),
                     ContextStatus(reviewer.ContextWindow)
                 })
        {
            if (slot.Length > 0)
            {
                text += "  ·  " + slot;
            }
        }

        return text;
    }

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
            ReviewerModelCompletions(extended: false),
            ReviewerThinkingCompletions(_settings.ApprovalModel),
            ContextWindowSelection.Completions(_settings.ActiveModel),
            CompactionModelCompletions(),
            CompactionThinkingCompletions(),
            CatalogSlotCompletions.For(_settings.ActiveModel.ServiceTiers),
            CatalogSlotCompletions.For(_settings.ActiveModel.Speeds),
            ReviewerSlotCompletions(_settings.ApprovalModel, serviceTier: true),
            ReviewerSlotCompletions(_settings.ApprovalModel, serviceTier: false),
            ExtendedApprovalCompletions(),
            CompactionSlotCompletions(serviceTier: true),
            CompactionSlotCompletions(serviceTier: false),
            ReviewerContextCompletions(_settings.ApprovalModel),
            CompactionContextCompletions(),
            ResourceCompletions(),
            TopicCompletions());
        menu = menu.Select(command => command.Name switch
        {
            "agents" => command with { Arguments = AgentCompletions() },
            "mode" => command with { Arguments = ModeCompletions() },
            "theme" => command with { Arguments = ThemeCompletions() },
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

    private IReadOnlyList<SlashCompletion> ReviewerModelCompletions(bool extended)
    {
        var noun = extended ? "extended approval" : "the approval model";
        var options = new List<SlashCompletion>
        {
            new("on", "Turn " + noun + " on", ["on"]),
            new("off", "Turn " + noun + " off", ["off"])
        };
        var provider = _settings.Provider;
        if (Reviewer(extended).Provider is string stored)
        {
            try
            {
                var parsed = ProviderName.Parse(stored);
                _ = _settings.Catalog.Get(parsed);
                provider = parsed;
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                provider = _settings.Provider;
            }
        }

        options.AddRange(ModelCompletions.For(_settings.Catalog, provider));
        return options;
    }

    private IReadOnlyList<SlashCompletion> ReviewerThinkingCompletions(ApprovalModelSettings reviewer)
    {
        if (ReviewerCatalogModel(reviewer) is not { } model)
        {
            return [];
        }

        return ThinkingCompletions.For(model);
    }

    private IReadOnlyList<SlashCompletion> ReviewerSlotCompletions(
        ApprovalModelSettings reviewer,
        bool serviceTier)
    {
        if (ReviewerCatalogModel(reviewer) is not { } model)
        {
            return [];
        }

        return CatalogSlotCompletions.For(serviceTier ? model.ServiceTiers : model.Speeds);
    }

    private IReadOnlyList<SlashCompletion> ReviewerContextCompletions(ApprovalModelSettings reviewer) =>
        ReviewerCatalogModel(reviewer) is { ContextWindows.Count: > 1 } model
            ? ContextWindowSelection.Completions(model)
            : [];

    private IReadOnlyList<SlashCompletion> CompactionContextCompletions()
    {
        var compaction = _settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            var model = _settings.Catalog.GetModel(new ProviderName(compaction.Provider), compaction.Model);
            return model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : [];
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    private ModelSettings? ReviewerCatalogModel(ApprovalModelSettings reviewer)
    {
        if (reviewer.Provider is null || reviewer.Model is null)
        {
            return null;
        }

        try
        {
            return _settings.Catalog.GetModel(new ProviderName(reviewer.Provider), reviewer.Model);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return null;
        }
    }

    private IReadOnlyList<SlashCompletion> ExtendedApprovalCompletions()
    {
        var reviewer = _settings.ExtendedApproval.Reviewer;
        var options = new List<SlashCompletion>(ReviewerModelCompletions(extended: true));
        options.Add(Nested("thinking", "Cycle or set the extended reviewer thinking gear",
            ReviewerThinkingCompletions(reviewer)));
        options.Add(Nested("tier", "Cycle or set the extended reviewer service tier",
            ReviewerSlotCompletions(reviewer, serviceTier: true)));
        options.Add(Nested("speed", "Cycle or set the extended reviewer speed",
            ReviewerSlotCompletions(reviewer, serviceTier: false)));
        options.Add(Nested("context", "Cycle or set the extended reviewer context budget",
            ReviewerContextCompletions(reviewer)));
        options.Add(Nested("trigger", "Lowest primary risk level that runs the extended check",
        [
            new("low", "Every review allow", ["low"]),
            new("medium", "Primary risk medium or high", ["medium"]),
            new("high", "Primary risk high only", ["high"])
        ]));
        options.Add(Nested("primary", "Show the primary verdict to the extended reviewer",
        [
            new("on", "Include the primary verdict", ["on"]),
            new("off", "Judge the action on its own", ["off"])
        ]));
        return options;

        static SlashCompletion Nested(string name, string help, IReadOnlyList<SlashCompletion> arguments) =>
            arguments.Count > 0
                ? new SlashCompletion(name, help, [name], arguments, ArgumentsOptional: name is "thinking" or "tier" or "speed" or "context")
                : new SlashCompletion(name, help, [name]);
    }

    /// <summary>
    /// <c>/topic</c> subcommands. <c>model</c> offers the session model and
    /// every catalog model; <c>thinking</c> follows the topic model, and
    /// <c>tier</c>, <c>speed</c>, and <c>context</c> appear only for an own
    /// model that offers a choice.
    /// </summary>
    private IReadOnlyList<SlashCompletion> TopicCompletions()
    {
        var topic = _settings.TopicModel;
        var provider = topic.Provider is string stored && ProviderName.TryParse(stored, out var parsed) && parsed is not null
            ? parsed
            : _settings.Provider;
        IReadOnlyList<SlashCompletion> models;
        try
        {
            models = ModelCompletions.For(_settings.Catalog, provider);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            models = ModelCompletions.For(_settings.Catalog, _settings.Provider);
        }

        ModelSettings? model = null;
        try
        {
            model = TopicCatalogModel();
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            model = null;
        }

        var options = new List<SlashCompletion>
        {
            new("set", "Name the session", ["set"]),
            new("clear", "Remove the session topic", ["clear"]),
            new("regenerate", "Ask the topic model again", ["regenerate"]),
            new("on", "Turn topic naming on", ["on"]),
            new("off", "Turn topic naming off", ["off"]),
            new(
                "resume",
                "Name resumed sessions that have no topic",
                ["resume"],
                [
                    new SlashCompletion("on", "Name a resumed session without a topic", ["on"]),
                    new SlashCompletion("off", "Leave a resumed session unnamed", ["off"])
                ]),
            new(
                "model",
                "Select the topic model, or session for the session model",
                ["model"],
                [new SlashCompletion("session", "Name topics with the session model", ["session"]), .. models],
                ArgumentsOptional: true)
        };
        if (model is not null)
        {
            AddNested("thinking", "Cycle or set the topic model thinking gear", ThinkingCompletions.For(model));
            if (!topic.UsesSessionModel)
            {
                AddNested("tier", "Cycle or set the topic model service tier", CatalogSlotCompletions.For(model.ServiceTiers));
                AddNested("speed", "Cycle or set the topic model speed", CatalogSlotCompletions.For(model.Speeds));
                AddNested(
                    "context",
                    "Cycle or set the topic model context budget",
                    model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : []);
            }
        }

        return options;

        void AddNested(string name, string help, IReadOnlyList<SlashCompletion> values)
        {
            if (values.Count > 0)
            {
                options.Add(new SlashCompletion(name, help, [name], values, ArgumentsOptional: true));
            }
        }
    }

    /// <summary>
    /// <c>/describe image|audio|video|document</c> with switch, model, and that
    /// model's own thinking, tier, speed, and context completions.
    /// </summary>
    private IReadOnlyList<SlashCompletion> ResourceCompletions()
    {
        var options = new List<SlashCompletion>();
        foreach (var kind in ResourceKinds.All)
        {
            var resource = _settings.ResourceModels.For(kind);
            var word = ResourceKinds.Word(kind);
            ModelSettings? model = null;
            if (resource.HasSelection)
            {
                try
                {
                    model = _settings.Catalog.GetModel(new ProviderName(resource.Provider!), resource.Model!);
                }
                catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
                {
                    model = null;
                }
            }

            var provider = resource.Provider is string stored && ProviderName.TryParse(stored, out var parsed) && parsed is not null
                ? parsed
                : _settings.Provider;
            IReadOnlyList<SlashCompletion> models;
            try
            {
                models = ModelCompletions.For(_settings.Catalog, provider);
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                models = ModelCompletions.For(_settings.Catalog, _settings.Provider);
            }

            var nested = new List<SlashCompletion>
            {
                new("on", "Turn the " + word + " model on", ["on"]),
                new("off", "Turn the " + word + " model off", ["off"]),
                new("model", "Select the " + word + " model", ["model"], models)
            };
            if (model is not null)
            {
                AddNested(nested, "thinking", "Cycle or set the " + word + " model thinking gear", ThinkingCompletions.For(model));
                AddNested(nested, "tier", "Cycle or set the " + word + " model service tier", CatalogSlotCompletions.For(model.ServiceTiers));
                AddNested(nested, "speed", "Cycle or set the " + word + " model speed", CatalogSlotCompletions.For(model.Speeds));
                AddNested(
                    nested,
                    "context",
                    "Cycle or set the " + word + " model context budget",
                    model.ContextWindows.Count > 1 ? ContextWindowSelection.Completions(model) : []);
            }

            var help = "Show or set the " + word + " description model";
            options.Add(new SlashCompletion(word, help, [word], nested, ArgumentsOptional: true));
        }

        return options;

        static void AddNested(List<SlashCompletion> into, string name, string help, IReadOnlyList<SlashCompletion> values)
        {
            if (values.Count > 0)
            {
                into.Add(new SlashCompletion(name, help, [name], values, ArgumentsOptional: true));
            }
        }
    }

    private IReadOnlyList<SlashCompletion> CompactionModelCompletions()
    {
        var options = new List<SlashCompletion>
        {
            new("on", "Turn the compaction model on", ["on"]),
            new("off", "Turn the compaction model off", ["off"])
        };
        var provider = _settings.Provider;
        if (_settings.CompactionModel.Provider is string stored)
        {
            try
            {
                var parsed = ProviderName.Parse(stored);
                _ = _settings.Catalog.Get(parsed);
                provider = parsed;
            }
            catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
            {
                provider = _settings.Provider;
            }
        }

        options.AddRange(ModelCompletions.For(_settings.Catalog, provider));
        return options;
    }

    private IReadOnlyList<SlashCompletion> CompactionSlotCompletions(bool serviceTier)
    {
        var compaction = _settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            var model = _settings.Catalog.GetModel(new ProviderName(compaction.Provider), compaction.Model);
            return CatalogSlotCompletions.For(serviceTier ? model.ServiceTiers : model.Speeds);
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    private IReadOnlyList<SlashCompletion> CompactionThinkingCompletions()
    {
        var compaction = _settings.CompactionModel;
        if (compaction.Provider is null || compaction.Model is null)
        {
            return [];
        }

        try
        {
            return ThinkingCompletions.For(
                _settings.Catalog.GetModel(
                    new ProviderName(compaction.Provider),
                    compaction.Model));
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
        {
            return [];
        }
    }

    private SessionChrome CurrentChrome() =>
        new(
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
            ReviewerChromeOf(_settings.ApprovalModel),
            _settings.ExtendedApproval.Enabled
                ? new ExtendedApprovalChrome(
                    ReviewerChromeOf(_settings.ExtendedApproval.Reviewer)!,
                    DisplayCase.Token(_settings.ExtendedApproval.Trigger.Value),
                    _settings.ExtendedApproval.IncludePrimaryReview)
                : null,
            _settings.CompactionModel.Enabled
                ? SideModelChromeOf(
                    _settings.CompactionModel.Provider!,
                    _settings.CompactionModel.Model!,
                    _settings.CompactionModel.ThinkingEffort,
                    _settings.CompactionModel.ServiceTier,
                    _settings.CompactionModel.Speed,
                    _settings.CompactionModel.ContextWindow)
                : null,
            ResourceChromeOf(_settings.ResourceModels.Image),
            ResourceChromeOf(_settings.ResourceModels.Audio),
            ResourceChromeOf(_settings.ResourceModels.Video),
            CurrentTopic() ?? string.Empty,
            ResourceChromeOf(_settings.ResourceModels.Document));

    private static SideModelChrome? ResourceChromeOf(ResourceModelSettings resource) =>
        resource.Enabled
            ? SideModelChromeOf(
                resource.Provider!,
                resource.Model!,
                resource.ThinkingEffort,
                resource.ServiceTier,
                resource.Speed,
                resource.ContextWindow)
            : null;

    private static SideModelChrome SideModelChromeOf(
        string provider,
        string model,
        ThinkingSelection thinking,
        string? serviceTier,
        string? speed,
        int? contextWindow) =>
        new(
            provider,
            model,
            thinking == ThinkingSelection.Default ? string.Empty : "Think " + ThinkingLabel.For(thinking),
            CatalogSlotStatus.For("Tier", serviceTier),
            CatalogSlotStatus.For("Speed", speed),
            ContextStatus(contextWindow));

    private static string ContextStatus(int? contextWindow) =>
        contextWindow is int window ? "Context " + ContextWindowSelection.Format(window) : string.Empty;

    private static ReviewerChrome? ReviewerChromeOf(ApprovalModelSettings reviewer) =>
        reviewer.Enabled
            ? new ReviewerChrome(
                reviewer.Provider!,
                reviewer.Model!,
                reviewer.ThinkingEffort == ThinkingSelection.Default
                    ? string.Empty
                    : "Think " + ThinkingLabel.For(reviewer.ThinkingEffort),
                CatalogSlotStatus.For("Tier", reviewer.ServiceTier),
                CatalogSlotStatus.For("Speed", reviewer.Speed),
                ContextStatus(reviewer.ContextWindow))
            : null;

    private void RefreshChrome()
    {
        Publish(new ChromeChanged(CurrentChrome()));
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
        Publish(new QueueChanged(QueueSnapshot()));
    }

    private IReadOnlyList<string> QueueSnapshot() =>
        _deferredStops.Count == 0
            ? _queue.Snapshot()
            : [.. _deferredStops, .. _queue.Snapshot()];

    // Follow-up text only. Leave _deferredStops so a later /clear, /resume,
    // or /fork still runs in the order it was typed.
    private void DiscardQueue()
    {
        _queue.Clear();
        ShowQueue();
    }

    /// <summary>
    /// The side question currently in flight, if one has been started.
    /// </summary>
    internal Task SideQuestionTask => _sideTask ?? Task.CompletedTask;

    /// <summary>
    /// Cancels the side question without interrupting the main turn.
    /// </summary>
    public bool TryCancelSideQuestion()
    {
        lock (_sideGate)
        {
            if (!_sideRunning || _sideSource is null)
            {
                return false;
            }

            _sideSource.Cancel();
            return true;
        }
    }

    /// <summary>
    /// Drops the in-memory side questions for this process.
    /// </summary>
    public void ClearSideQuestions()
    {
        CancelAndClearSide(announce: true);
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
            CloseRecallWindow();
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
                CloseRecallWindow();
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

        if (PrepareSubmittedDraft(trimmed))
        {
            QueueFollowUp(AttachPendingImages(trimmed));
        }
    }

    private bool PrepareSubmittedDraft(string text)
    {
        if (_multimodalClient is null && ReferencesImage(text, ImageSnapshot()))
        {
            Error("The selected model and provider do not support image input. Remove the images or switch to a model that supports them.");
            return false;
        }

        PruneDraftImages(text);
        return true;
    }

    private void QueueFollowUp(string text, bool quickPrompt = false)
    {
        _queue.Enqueue(text, CurrentOrigin, interruptAfterTools: !quickPrompt, preserveText: quickPrompt);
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
                ChangeModel(command.Argument);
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
                or SessionVerb.Tools or SessionVerb.Skills or SessionVerb.Rules
                or SessionVerb.PromptSet or SessionVerb.PromptAttachment => string.IsNullOrWhiteSpace(command.Argument),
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
        CloseRecallWindow();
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
                ChangeTodos(command.Argument);
                return true;
            case SessionVerb.Sessions:
                ShowSessions(command.Argument);
                return true;
            case SessionVerb.Agents:
                ChangeAgents(command.Argument);
                return true;
            case SessionVerb.Tokens:
                ChangeEstimatedTokens(command.Argument);
                return true;
            case SessionVerb.Verbose:
                ChangeVerbose(command.Argument);
                return true;
            case SessionVerb.StatusLine:
                ChangeStatusLine(command.Argument);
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
                ChangeTopic(command.Argument);
                return true;
            case SessionVerb.Tools:
                ShowTools();
                return true;
            case SessionVerb.Skills:
                ShowSkills();
                return true;
            case SessionVerb.Rules:
                ChangeRules(command.Argument);
                return true;
            case SessionVerb.PromptSet:
                ChangePromptSet(command.Argument);
                return true;
            case SessionVerb.PromptAttachment:
                ChangePromptAttachments(command.Argument);
                return true;
            case SessionVerb.Access:
                ChangeAccess(command.Argument);
                return true;
            case SessionVerb.Describe:
                ChangeResourceModel(command.Argument);
                return true;
            case SessionVerb.Compact:
                ChangeCompactionSummary(command.Argument);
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
                else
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

        var next = _queue.Drain();
        ShowQueue();
        if (next is not null)
        {
            await StartTurnAsync(next, cancellationToken, attachPendingImages: false);
        }

        return false;
    }

    private async Task StartTurnAsync(
        string input,
        CancellationToken cancellationToken,
        bool attachPendingImages = true,
        bool resumePursuit = false,
        Func<CancellationToken, Task<TurnResult>>? retryFailedRequest = null,
        IReadOnlyList<ChatItem>? retryTranscript = null)
    {
        var message = input;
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
            message = attachPendingImages ? AttachPendingImages(input) : input;
            message = await _hooks.OnUserMessageAsync(message, cancellationToken);
            Publish(new UserMessageSent(message));
            var user = new ChatMessage(ChatRole.User, message);
            _transcript.Add(user);
            CommitArchive([user]);
            var images = ImageSnapshot();
            foreach (var number in _draftImages.Keys.ToArray())
            {
                if (message.Contains(images[number].TrustedMarker, StringComparison.Ordinal))
                {
                    _draftImages.Remove(number);
                }
            }
        }

        _pursueResume = resumePursuit;
        var turnSource = new CancellationTokenSource();
        _turnSource = turnSource;
        _turnActive = true;
        Volatile.Write(ref _providerUsage, Volatile.Read(ref _providerUsage).NextTurn());
        lock (_usageGate)
        {
            _turnCumulativeBaseline = _shownCumulative;
        }

        _turnUserText = message;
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
            _pursue is { Status: PursueStatus.Active } ? _settings.PursueLimits.ToTurnLimits() : _settings.ExecutionBudget);
        _childModelCalls = 0;
        _childToolCalls = 0;
        _childTurnUsage = null;
        _childUsageComplete = true;
        _parentTurnUsage = null;
        _childLiveUsage.Clear();
        try
        {
            await _hooks.OnTurnStartedAsync(
                new PluginTurn(_sessionId, CurrentModeName(), message),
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

        OpenRecallWindow(message);
        Publish(new TurnStarted());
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

    private PursueDocument? WritePursue() =>
        _pursue is { } state
            ? new PursueDocument
            {
                Id = state.Id,
                RunId = state.RunId,
                History = state.History,
                Objective = state.Objective,
                Status = PursueState.StatusToken(state.Status),
                ReasonCode = state.ReasonCode,
                Reason = state.Reason,
                Checks = state.Checks,
                Continuations = state.Continuations,
                Stalls = state.Stalls,
                NextStep = state.NextStep
            }
            : null;

    /// <summary>
    /// A pursuit never resumes on its own: one saved as active was running when
    /// the process ended, so it comes back paused.
    /// </summary>
    private static PursueState? ReadPursue(PursueDocument? document)
    {
        if (document is null
            || string.IsNullOrWhiteSpace(document.Objective)
            || document.Objective.Length > PursueState.MaximumObjectiveCharacters)
        {
            return null;
        }

        var history = document.History ?? [];
        var lastCheck = history.LastOrDefault(check => check.RunId == document.RunId);
        var lastNextStep = history.LastOrDefault(check =>
            check.RunId == document.RunId && check.NextStep.Length > 0)?.NextStep;
        var state = PursueState.Start(document.Objective) with
        {
            Id = document.Id ?? Guid.NewGuid().ToString("N"),
            RunId = document.RunId ?? string.Empty,
            History = history,
            Checks = Math.Max(0, document.Checks ?? lastCheck?.Index ?? 0),
            Continuations = Math.Max(0, document.Continuations ?? 0),
            Stalls = Math.Max(0, document.Stalls ?? 0),
            NextStep = document.NextStep ?? lastNextStep ?? string.Empty
        };
        var reasonCode = document.ReasonCode ?? string.Empty;
        var reason = document.Reason ?? string.Empty;
        return document.Status switch
        {
            "paused" => state.Stopped(PursueStatus.Paused, reasonCode, reason),
            "blocked" => state.Stopped(PursueStatus.Blocked, reasonCode, reason),
            "complete" => state.Stopped(PursueStatus.Complete, reasonCode, reason),
            "active" => state.Stopped(PursueStatus.Paused, PursueReasonCodes.Restarted, "The session was restarted while the objective was running."),
            _ => state.Stopped(PursueStatus.Paused, PursueReasonCodes.Restarted, "The saved objective status was not recognized.")
        };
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
                ChangePursueLimit(request);
                return;
            case PursueArguments.Action.Compaction:
                ChangePursueCompaction(request);
                return;
            default:
                ChangePursueModel(request);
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
        CloseRecallWindow();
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

    private void ChangePursueLimit(PursueArguments.Request request)
    {
        PursueLimits next;
        try
        {
            next = _settings.PursueLimits.With(request.Value!, request.Number);
        }
        catch (ArgumentException exception)
        {
            Error(exception.Message);
            return;
        }

        SaveSettings(settings => settings.WithPursueLimits(next));
        ShowPursueStatus();
    }

    private void ChangePursueCompaction(PursueArguments.Request request)
    {
        var current = _settings.PursueModel.Compaction;
        CompactionModelSettings next;
        switch (request.Number)
        {
            case 0:
                if (request.Value is null)
                {
                    next = CompactionModelSettings.Off;
                    break;
                }

                if (!ModelSelection.TryResolve(
                        _settings.Catalog,
                        current.Provider is string stored ? new ProviderName(stored) : _settings.Provider,
                        request.Value,
                        out var selection,
                        out var error)
                    || selection is null)
                {
                    Error((error ?? string.Empty).Replace("/model", "/pursue compaction model", StringComparison.Ordinal));
                    return;
                }

                next = new CompactionModelSettings(true, selection.Provider.Value, selection.Model, current.ThinkingEffort);
                break;
            case 1:
                if (!current.HasSelection)
                {
                    Error("Select a pursue compaction model first with /pursue compaction model <provider model>.");
                    return;
                }

                var model = _settings.Catalog.GetModel(new ProviderName(current.Provider!), current.Model!);
                if (!TrySelectThinking(model, current.ThinkingEffort, request.Value, "pursue compaction model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (!current.HasSelection)
                {
                    Error("Select a pursue compaction model first with /pursue compaction model <provider model>.");
                    return;
                }

                if (!TrySelectSlot(
                        request.Slot,
                        _settings.Catalog.GetModel(new ProviderName(current.Provider!), current.Model!),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "pursue compaction model",
                        out var selected))
                {
                    return;
                }

                next = request.Slot.Slot switch
                {
                    SideModelSlot.ServiceTier => current.WithServiceTier(selected.Token),
                    SideModelSlot.Speed => current.WithSpeed(selected.Token),
                    _ => current.WithContextWindow(selected.Window)
                };
                break;
        }

        var updated = _settings.PursueModel.WithCompaction(next);
        try
        {
            SaveSettings(settings => settings.WithPursueModel(updated));
        }
        catch (InvalidOperationException exception)
        {
            Error(exception.Message);
            return;
        }

        PublishOptions();
        ShowPursueStatus();
    }

    private void ChangePursueModel(PursueArguments.Request request)
    {
        var current = _settings.PursueModel;
        PursueModelSettings next;
        switch (request.Action)
        {
            case PursueArguments.Action.Model:
                if (request.Value is null)
                {
                    next = current.WithModel(null, null);
                    break;
                }

                if (!ModelSelection.TryResolve(
                        _settings.Catalog,
                        current.Provider is string stored ? new ProviderName(stored) : _settings.Provider,
                        request.Value,
                        out var selection,
                        out var error)
                    || selection is null)
                {
                    Error((error ?? string.Empty).Replace("/model", "/pursue model", StringComparison.Ordinal));
                    return;
                }

                next = current.WithModel(selection.Provider.Value, selection.Model);
                break;
            case PursueArguments.Action.Thinking:
                if (!TrySelectThinking(PursueCatalogModel(), current.ThinkingEffort, request.Value, "pursue model", out var gear))
                {
                    return;
                }

                next = current.WithThinkingEffort(gear);
                break;
            default:
                if (current.UsesSessionModel)
                {
                    Error("The pursue model uses the session model and its /tier, /speed, and /context choice. "
                        + "Select its own model with /pursue model <provider model> first.");
                    return;
                }

                if (!TrySelectSlot(
                        request.Slot,
                        PursueCatalogModel(),
                        current.ServiceTier,
                        current.Speed,
                        current.ContextWindow,
                        "pursue model",
                        out var selected))
                {
                    return;
                }

                next = request.Slot.Slot switch
                {
                    SideModelSlot.ServiceTier => current.WithServiceTier(selected.Token),
                    SideModelSlot.Speed => current.WithSpeed(selected.Token),
                    _ => current.WithContextWindow(selected.Window)
                };
                break;
        }

        try
        {
            SaveSettings(settings => settings.WithPursueModel(next));
        }
        catch (InvalidOperationException exception)
        {
            Error(exception.Message);
            return;
        }

        PublishOptions();
        ShowPursueStatus();
    }

    /// <summary>The catalog entry the pursue check uses: its own model, or the session model.</summary>
    private ModelSettings PursueCatalogModel()
    {
        var pursue = _settings.PursueModel;
        return pursue.UsesSessionModel
            ? _settings.ActiveModel
            : _settings.Catalog.GetModel(new ProviderName(pursue.Provider!), pursue.Model!);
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
        var text = PromptBinder.Apply(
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

        var context = CurrentPromptContext().WithMode("pursue");
        var system = _prompts.ComposePursue(context, _placeholders);
        var marker = Guid.NewGuid().ToString("N");
        var userParts = PromptBinder.Apply(
            _prompts.PursueUser,
            new PromptBinding(
                Session: context,
                Placeholders: _placeholders,
                Pursue: new PursuePromptContext(state.Objective, marker, CurrentModeName())))
            .Split(marker, StringSplitOptions.None);

        // Use the bound template so repeated conversation placeholders share the input budget.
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
            _settings.PursueModel.ThinkingEffort.ToReasoningOptions(selected.ActiveModel));
        IStreamingChatClient? client = null;
        var owned = false;
        ChatResponse response;
        try
        {
            client = CreateClient(selected, auxiliary: true);
            owned = !ReferenceEquals(client, _client);
            var checkClient = client;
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
            return PursueCheck.Failed(PursueCheckFailure.Request, "The pursue check failed: " + FailureText(exception));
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
        }
        catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            Note("The pursue summary model is unavailable: " + exception.Message);
            return null;
        }

        var limits = LimitsFor(checker, summarySelection);
        var facts = CurrentPromptContext().WithMode("compaction");
        IStreamingChatClient? summaryClient = null;
        try
        {
            summaryClient = CreateClient(summarySelection.WithOutputTokenCap(limits.SummaryOutputCap()), auxiliary: true);
            var budgeted = new ChildSummaryClient(summaryClient, _sharedBudget, () => { });
            var compactor = new ContextCompactor(
                budgeted,
                _settings.Retry.ToOptions(),
                attempt => Publish(new RetryScheduled(attempt)),
                systemText: () => CompactionPrompt.ComposeSystem(facts, _placeholders, _prompts.CompactionSystem),
                reportResponse: (response, _) =>
                {
                    lock (_usageGate)
                    {
                        _ledger.RecordChildUsage(1, 0, response.Usage);
                    }

                    return Task.CompletedTask;
                },
                userText: (conversation, todoText, prior) => CompactionPrompt.UserText(
                    conversation, todoText, prior, CurrentPromptBinding(facts), _prompts.CompactionUser),
                reasoning: summarySelection.ThinkingEffort.ToReasoningOptions(summarySelection.ActiveModel),
                requireDefaultStructure: () => CompactionPrompt.RequiresDefaultStructure(_prompts.CompactionUser));
            var result = await compactor.CompactAsync(transcript, string.Empty, limits, cancellationToken);
            return result.Compacted ? result.Transcript : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Note("The pursue summary failed, so older entries were dropped instead: " + FailureText(exception));
            return null;
        }
        finally
        {
            DisposeClient(summaryClient);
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
            _multimodalClient is not null,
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
        var images = ImageSnapshot();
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

    private Task<TurnResult> ExecuteTurnAsync(CancellationToken cancellationToken)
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
        if (_multimodalClient is not null)
        {
            var client = _multimodalClient;
            var executor = CurrentMultimodalExecutor();
            var reasoning = CurrentReasoning();
            var retry = _settings.Retry.ToOptions();
            var resourceTrim = _settings.EffectiveResourceTrim;

            Task<TurnResult> Run(
                IReadOnlyList<ChatItem> transcript,
                CancellationToken token,
                MultimodalChatRequest? initialRequest = null)
            {
                var turn = new MultimodalStreamingTurn(
                    client,
                    executor,
                    limits,
                    ImageSnapshot(),
                    this,
                    reasoning,
                    CompactRoundAsync,
                    retry,
                    ReserveImageNumber,
                    AddImage,
                    ImageSnapshot,
                    CommitTurnItems,
                    PrepareOutboundAsync,
                    (response, responseToken) => ReportModelResponseAsync(CurrentModelPurpose(), response, responseToken),
                    _sharedBudget,
                    (context, held) => _resourceTrimmer.Apply(context, held, resourceTrim),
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

        var textClient = _client;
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

    private string AttachPendingImages(string input)
    {
        var origin = CurrentOrigin;
        var mine = _pendingImages.Where(pending => pending.Origin == origin).ToArray();
        if (mine.Length == 0)
        {
            return input;
        }

        var images = ImageSnapshot();
        var markers = string.Join(
            ' ',
            mine.Select(pending => images[pending.Number].TrustedMarker));
        _pendingImages.RemoveAll(pending => pending.Origin == origin);
        return input.Length == 0 ? markers : input + "\n\n" + markers;
    }

    private bool HasReferencedImages()
    {
        var images = ImageSnapshot();
        if (images.Count == 0)
        {
            return false;
        }

        return _queue.Snapshot().Any(text => ReferencesImage(text, images))
            || _transcript.Any(item => item switch
            {
                ChatMessage message => ReferencesImage(message.Text, images),
                ToolResult result => ReferencesImage(result.Text, images),
                _ => false
            });
    }

    private static bool ReferencesImage(string text, IReadOnlyDictionary<int, ImageAttachment> images) =>
        ImageMarkerText.Matches(text).Any(marker =>
            int.TryParse(marker.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && images.ContainsKey(number));

    private void CommitArchive(IReadOnlyList<ChatItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        lock (_archiveGate)
        {
            foreach (var item in items)
            {
                if (item is ChatMessage message && message.Role == ChatRole.System)
                {
                    continue;
                }

                _archive.Add(item);
            }
        }
    }

    private void RecordSummaryInArchive(string summary)
    {
        lock (_archiveGate)
        {
            _archive.Add(new ChatMessage(ChatRole.System, summary));
        }
    }

    private IReadOnlyList<ChatItem> SideBaseSnapshot() =>
        _turnActive ? [.. _transcript] : ArchiveSnapshot();

    private List<ChatItem> ArchiveSnapshot()
    {
        lock (_archiveGate)
        {
            return [.. _archive];
        }
    }

    private (List<ChatItem> Snapshot, int Count) ArchiveSnapshotWithCount()
    {
        lock (_archiveGate)
        {
            return ([.. _archive], _archive.Count);
        }
    }

    private int ArchiveCount()
    {
        lock (_archiveGate)
        {
            return _archive.Count;
        }
    }

    private IReadOnlyList<ChatItem> SideConversation(IReadOnlyList<ChatItem> archive)
    {
        var body = archive;
        if (body.Count > 0
            && body[0] is ChatMessage system
            && system.Role == ChatRole.System
            && !CompactionSelection.IsSummary(system))
        {
            body = body.Skip(1).ToArray();
        }

        // The archive keeps the raw turns, so a summary recorded after them
        // would only repeat what the side question already sees.
        var seenTurn = false;
        var kept = new List<ChatItem>(body.Count);
        foreach (var item in body)
        {
            if (ErrorWritten.ArchivedTurnFailure(item) is not null
                || (CompactionSelection.IsSummary(item) && seenTurn))
            {
                continue;
            }

            seenTurn |= !CompactionSelection.IsSummary(item);
            kept.Add(item);
        }

        return [new ChatMessage(ChatRole.System, CurrentSystemText()), .. kept];
    }

    private bool IsReferencedInTranscript(string marker, IReadOnlyList<ChatItem> archiveSnapshot) =>
        ContainsMarker(_transcript, marker) || ContainsMarker(archiveSnapshot, marker);

    private static bool ContainsMarker(IReadOnlyList<ChatItem> items, string marker) =>
        items.Any(item => item switch
        {
            ChatMessage message => message.Text.Contains(marker, StringComparison.Ordinal),
            ToolResult result => result.Text.Contains(marker, StringComparison.Ordinal),
            _ => false
        });

    private HashSet<string> ReferencedImageMarkers(IReadOnlyList<ChatItem> archiveSnapshot)
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        AddReferencedImageMarkers(referenced, _transcript);
        AddReferencedImageMarkers(referenced, archiveSnapshot);
        return referenced;
    }

    private static void AddReferencedImageMarkers(
        HashSet<string> markers,
        IReadOnlyList<ChatItem> items)
    {
        foreach (var item in items)
        {
            var text = item switch
            {
                ChatMessage message => message.Text,
                ToolResult result => result.Text,
                _ => null
            };
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (Match match in ImageMarkerText.Matches(text))
            {
                markers.Add(match.Value);
            }
        }
    }

    private static IReadOnlyList<ChatItem> ReconcilePendingToolCalls(IReadOnlyList<ChatItem> items)
    {
        var completedToolCalls = new HashSet<string>(
            items.OfType<ToolResult>().Select(static result => result.CallId),
            StringComparer.Ordinal);
        var reconciled = new List<ChatItem>(items);
        foreach (var call in items.OfType<ToolCall>())
        {
            if (completedToolCalls.Contains(call.CallId))
            {
                continue;
            }

            reconciled.Add(new ToolResult(call.CallId, "Tool execution was interrupted by user.", ToolResultStatus.Failure));
            completedToolCalls.Add(call.CallId);
        }

        return reconciled;
    }

    private int NextImageNumber() =>
        ImageSnapshot().Keys.Concat(_unavailableImages.Select(static image => image.Number))
            .DefaultIfEmpty(0)
            .Max() + 1;

    private int ReserveImageNumber()
    {
        lock (_imagesGate)
        {
            return _nextImageNumber++;
        }
    }

    private void AddImage(ImageAttachment image)
    {
        lock (_imagesGate)
        {
            _images.Add(image.Number, image);
        }
    }

    private Dictionary<int, ImageAttachment> ImageSnapshot()
    {
        lock (_imagesGate)
        {
            return new Dictionary<int, ImageAttachment>(_images);
        }
    }

    private void PruneDraftImages(string input, bool includeQueue = true, bool allOrigins = false)
    {
        if (_draftImages.Count == 0)
        {
            return;
        }

        IReadOnlyList<string> queued = includeQueue ? _queue.Snapshot() : [];
        var (archiveSnapshot, archiveCount) = ArchiveSnapshotWithCount();
        if (ArchiveCount() != archiveCount)
        {
            archiveSnapshot = ArchiveSnapshot();
        }

        var images = ImageSnapshot();
        var origin = CurrentOrigin;
        foreach (var (number, owner) in _draftImages.ToArray())
        {
            if (!allOrigins && owner != origin)
            {
                continue;
            }

            var image = images[number];
            if (input.Contains(image.TrustedMarker, StringComparison.Ordinal)
                || queued.Any(text => text.Contains(image.TrustedMarker, StringComparison.Ordinal)))
            {
                continue;
            }

            _draftImages.Remove(number);
            if (!IsReferencedInTranscript(image.TrustedMarker, archiveSnapshot))
            {
                lock (_imagesGate)
                {
                    _images.Remove(number);
                }
            }
        }
    }

    private ContextCompactor CreateCompactor(ReasoningOptions? reasoning = null) =>
        CreateCompactor(() => ResolveSummaryClient(), reasoning);

    private ContextCompactor CreateCompactor(Func<IChatClient> client, ReasoningOptions? reasoning = null) =>
        new(
            client,
            _settings.Retry.ToOptions(),
            attempt => Publish(new RetryScheduled(attempt)),
            () => ApplyPluginPrompt(
                CompactionPrompt.ComposeSystem(
                    CurrentPromptContext().WithMode("compaction"),
                    _placeholders,
                    _prompts.CompactionSystem),
                "compaction"),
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
            (conversation, todos, previous) => CompactionPrompt.UserText(
                conversation,
                todos,
                previous,
                CurrentPromptBinding(CurrentPromptContext().WithMode("compaction")),
                _prompts.CompactionUser),
            reasoning,
            () => CompactionPrompt.RequiresDefaultStructure(_prompts.CompactionUser));

    /// <summary>
    /// Collects the finished turn: records its transcript, compacts when over
    /// budget, saves the session, and publishes <see cref="TurnFinished"/>.
    /// Settings chosen during the turn apply afterwards.
    /// </summary>
    public async Task FinishTurnAsync(CancellationToken cancellationToken = default)
    {
        if (_turnTask is null)
        {
            return;
        }

        await CollectTurnAsync(_turnTask, cancellationToken);
        ApplyPendingSettings();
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
            CloseRecallWindow();
            _turnFailureSummary = "The turn encountered an unexpected error.";
        }
        finally
        {
            CancellationTokenSource? source;
            lock (_recallGate)
            {
                _turnActive = false;
                _turnTask = null;
                source = _turnSource;
                _turnSource = null;
            }

            source?.Dispose();
        }

        var stop = result?.StopReason ?? TurnStopReason.Failed;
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
            lock (_imagesGate)
            {
                _nextImageNumber = Math.Max(_nextImageNumber, NextImageNumber());
            }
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
            lock (_archiveGate)
            {
                _archive.Add(recorded.ToArchiveMessage());
            }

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
        lock (_usageGate)
        {
            _shownUsage = usage;
            _shownCumulative = _ledger.CumulativeUsage;
        }

        var reported = result;
        if (_childModelCalls > 0)
        {
            var accumulated = _childUsageComplete && result.AccumulatedUsage is not null && _childTurnUsage is not null
                ? SessionLedger.Add(result.AccumulatedUsage, _childTurnUsage) : null;
            reported = new TurnResult(result.StopReason, checked(result.ModelCallCount + _childModelCalls),
                checked(result.ToolCallCount + _childToolCalls), result.Usage, result.Transcript, accumulated);
        }
        Publish(new TurnFinished(
            reported,
            usage,
            _ledger.CumulativeUsage,
            _settings.ContextWindow));
        // After TurnFinished: the turn footer clears the progress row, which
        // would otherwise hide Naming Topic as soon as it appears.
        if (result.StopReason == TurnStopReason.Completed)
        {
            StartTopicIfNeeded();
        }
    }

    private void PublishCacheUsage()
    {
        // Reports can finish concurrently. Read the active ledger in event order
        // so a slow child or auxiliary call cannot publish an older snapshot.
        lock (_eventGate)
        {
            var usage = Volatile.Read(ref _providerUsage).CacheSnapshot().Usage;
            if (!ReferenceEquals(usage, _publishedCacheUsage))
            {
                _publishedCacheUsage = usage;
                Publish(new CacheUsageChanged(usage));
            }
        }
    }

    private void Publish(SessionEvent sessionEvent)
    {
        if (sessionEvent is NoteWritten
            or ErrorWritten
            or HelpRequested
            or StatusReported
            or StatsReported
            or TodosListed
            or ToolsListed
            or DocumentWritten)
        {
            CloseRecallWindow();
        }

        if (sessionEvent.Origin is null && _requestOrigin.Value is { } origin)
        {
            sessionEvent = sessionEvent with { Origin = origin };
        }

        lock (_eventGate)
        {
            _frontEnd.Observer.OnEvent(sessionEvent);
            if (sessionEvent is HistoryReplayed)
            {
                foreach (var child in _children.Snapshot())
                {
                    _frontEnd.Observer.OnEvent(new ChildSessionChanged(child, Guid.Empty));
                }
            }
        }
    }

    private void Note(string text)
    {
        CloseRecallWindow();
        Publish(new NoteWritten(text));
    }

    private void Error(string text) => Error(new ErrorWritten(text));

    private void Error(ErrorWritten error)
    {
        CloseRecallWindow();
        _inputCapture.Value?.Fail(error.Text);
        Publish(error);
    }

    private void SetActivity(SessionActivity activity)
    {
        Publish(new ActivityChanged(activity));
    }

    private TokenUsage? ShownUsage()
    {
        lock (_usageGate)
        {
            return _shownUsage;
        }
    }

    private TokenUsage? ShownCumulative()
    {
        lock (_usageGate)
        {
            return _shownCumulative;
        }
    }

    private void ShowUsage(TokenUsage? usage, TokenUsage? cumulativeUsage, bool interim = false)
    {
        lock (_usageGate)
        {
            _shownUsage = usage;
            _shownCumulative = cumulativeUsage;
        }

        Publish(new UsageChanged(
            usage,
            cumulativeUsage,
            _settings.ContextWindow,
            interim));
    }

    void ITurnObserver.OnStreamEvent(ChatStreamEvent streamEvent)
    {
        if (IsVisibleModelOutput(streamEvent))
        {
            CloseRecallWindow();
        }

        Publish(new StreamReceived(streamEvent));
    }

    void ITurnObserver.OnRetry(SessionRetryAttempt attempt)
    {
        CloseRecallWindow();
        Publish(new RetryScheduled(attempt));
    }

    void ITurnObserver.OnModelRoundStarted() => Publish(new ModelRoundStarted());

    void ITurnObserver.OnModelRoundFinished(string reason, TokenUsage? usage) =>
        Publish(new ModelRoundFinished(reason, usage));

    void ITurnObserver.OnModelRoundClosed()
    {
        Publish(new ModelRoundClosed());
    }

    void ITurnObserver.OnToolCalls(IReadOnlyList<ToolCall> calls)
    {
        if (calls.Count > 0)
        {
            CloseRecallWindow();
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
        CloseRecallWindow();
        _turnFault = message;
        _turnFailureSummary = summary;
        var rawNote = _hooks.TakeRawNote();
        if (rawNote is not null)
        {
            Note(rawNote);
        }
    }

    void ITurnObserver.OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage)
    {
        if (contextUsage is null && turnCumulativeUsage is null)
        {
            return;
        }

        _parentContextEstimated = false;
        TokenUsage? usage;
        TokenUsage? cumulative;
        lock (_usageGate)
        {
            usage = contextUsage ?? _shownUsage;
            _parentTurnUsage = turnCumulativeUsage;
            cumulative = LiveCumulativeUsage();
        }

        ShowUsage(usage, cumulative, interim: true);
    }

    private void ShowSideQuestion()
    {
        var occupied = false;
        lock (_sideGate)
        {
            occupied = _sideRunning
                || _sideExchanges.Count > 0
                || _sidePending is not null
                || _sideFailure is not null;
        }

        if (!occupied)
        {
            Error(SideQuestion.NoneToShow);
            return;
        }

        Publish(CaptureSide(announce: true));
    }

    private void AskSide(string question)
    {
        var sideBase = SideBaseSnapshot();
        IReadOnlyList<SideExchange> prior;
        CancellationToken token;
        long generation;
        var reasoning = CurrentReasoning();
        lock (_sideGate)
        {
            _sideSource?.Cancel();
            _sideSource?.Dispose();
            _sideSource = new CancellationTokenSource();
            token = _sideSource.Token;
            generation = ++_sideGeneration;
            _sidePending = question;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = true;
            prior = [.. _sideExchanges];
        }

        Publish(CaptureSide(announce: true));
        // The side question reports through events, not the input that asked it.
        var capture = _inputCapture.Value;
        _inputCapture.Value = null;
        try
        {
            _sideTask = RunSideAsync(sideBase, prior, question, reasoning, generation, token);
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
        var conversation = Microcompact(SideConversation(ReconcilePendingToolCalls(sideBase)));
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
        if (outcome.Kind == CompactionKind.Applied)
        {
            conversation = outcome.Transcript;
        }

        composed = SideQuestion.Compose(conversation, prior, question);
        return NeedsCompaction(composed, null) ? null : composed;
    }

    private async Task RunSideAsync(
        IReadOnlyList<ChatItem> sideBase,
        IReadOnlyList<SideExchange> prior,
        string question,
        ReasoningOptions? reasoning,
        long generation,
        CancellationToken cancellationToken)
    {
        IStreamingChatClient? client = null;
        IStreamingChatClient? summaryClient = null;
        var owned = false;
        var ownedSummary = false;
        try
        {
            client = CreateClient(_settings, auxiliary: true);
            owned = !ReferenceEquals(client, _client);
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
                prior,
                question,
                compactor,
                cancellationToken);
            if (conversation is null)
            {
                FailSide(generation, SideQuestion.TooLarge);
                return;
            }

            var prepared = await _hooks.PrepareModelAsync(
                PluginModelPurpose.Side,
                conversation,
                ImageMediaTypes(),
                false,
                cancellationToken);
            var request = new ChatRequest(ImageMarkerText.ForTextModel(prepared), [], reasoning);
            var assembler = new ChatStreamAssembler();
            var live = new StringBuilder();
            await foreach (var streamEvent in client.StreamAsync(request, cancellationToken))
            {
                if (streamEvent is ChatReasoningTextDelta reasoningDelta && reasoningDelta.Text.Length > 0)
                {
                    NoteSideThinking(generation);
                }
                else if (streamEvent is ChatTextDelta text)
                {
                    live.Append(text.Text);
                    NoteSideLive(generation, live.ToString());
                }

                assembler.Apply(streamEvent);
            }

            ChatResponse response;
            try
            {
                response = assembler.ToResponse();
            }
            catch (InvalidOperationException)
            {
                FailSide(generation, SideQuestion.NoAnswer);
                return;
            }

            await ReportModelResponseAsync(PluginModelPurpose.Side, response, cancellationToken);
            if (!SideQuestion.TryReadAnswer(response, out var answer, out var ignoredToolCall))
            {
                FailSide(
                    generation,
                    ignoredToolCall ? SideQuestion.CannotUseTools : SideQuestion.NoAnswer);
                return;
            }

            RememberSide(generation, question, answer);
        }
        catch (OperationCanceledException)
        {
            FailSide(generation, SideQuestion.Cancelled);
        }
        catch (Exception exception)
        {
            FailSide(
                generation,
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

    private void NoteSideThinking(long generation)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation == _sideGeneration && _sideRunning && !_sideThinking)
            {
                _sideThinking = true;
                publish = true;
            }
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void NoteSideLive(long generation, string live)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation == _sideGeneration && _sideRunning)
            {
                _sideLive = live;
                publish = true;
            }
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void RememberSide(long generation, string question, string answer)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation != _sideGeneration)
            {
                return;
            }

            _sideExchanges.Add(new SideExchange(question, answer));
            while (_sideExchanges.Count > SideQuestion.MemoryLimit)
            {
                _sideExchanges.RemoveAt(0);
            }

            _sidePending = null;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = false;
            publish = true;
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void FailSide(long generation, string message)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation != _sideGeneration)
            {
                return;
            }

            _sideFailure = message;
            _sideThinking = false;
            _sideRunning = false;
            publish = true;
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private SideQuestionSnapshot CaptureSide(bool announce)
    {
        lock (_sideGate)
        {
            return new SideQuestionSnapshot(
                announce,
                [.. _sideExchanges],
                _sideRunning,
                _sidePending ?? string.Empty,
                _sideLive,
                _sideRunning ? null : _sideFailure,
                _sideThinking);
        }
    }

    private void CancelAndClearSide(bool announce)
    {
        var publish = false;
        lock (_sideGate)
        {
            var occupied = _sideRunning
                || _sideExchanges.Count > 0
                || _sidePending is not null
                || _sideFailure is not null;
            _sideSource?.Cancel();
            _sideSource?.Dispose();
            _sideSource = null;
            _sideGeneration++;
            _sideExchanges.Clear();
            _sidePending = null;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = false;
            publish = announce && occupied;
        }

        if (publish)
        {
            Publish(SideQuestionSnapshot.Empty);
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

    private static string AppendMissing(string system, string block) =>
        block.Length == 0 || system.Contains(block, StringComparison.Ordinal)
            ? system
            : system + "\n\n" + block;

    private static bool StopsBusyTurn(SessionVerb verb) =>
        verb is SessionVerb.Quit
            or SessionVerb.Clear
            or SessionVerb.Resume
            or SessionVerb.Fork;
}
