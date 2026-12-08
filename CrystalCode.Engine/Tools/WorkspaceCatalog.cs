using Crystal.Tools;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Skills;
using CrystalCode.Engine.Tools.External;
using CrystalCode.Engine.Tools.Images;
using CrystalCode.Engine.Tools.Questions.Interfaces;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Tools;

/// <summary>
/// Builds Plan and Work tool catalogs for one workspace session.
/// </summary>
public static class WorkspaceCatalog
{
    public static ToolCatalog CreatePlan(
        Workspace workspace,
        TodoList todos,
        IUserPrompt prompt,
        PluginRegistry? registry = null,
        SkillCatalog? skills = null,
        ExternalCatalog? external = null,
        PluginCatalog? disk = null,
        ResourceDescriber? imageDescriber = null,
        IReadOnlyList<string>? disabledBuiltInTools = null,
        IReadOnlyList<ITool>? mcpTools = null,
        IReadOnlyDictionary<ResourceKind, ResourceDescriber>? describers = null,
        IReadOnlyList<ITool>? webTools = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(prompt);
        return new ToolCatalog(
            CreateTools(
                workspace,
                todos,
                prompt,
                registry,
                skills,
                external,
                HostToolCatalog.Plan,
                disk: disk,
                imageDescriber: imageDescriber,
                disabledBuiltInTools: disabledBuiltInTools,
                mcpTools: mcpTools,
                describers: describers,
                webTools: webTools));
    }

    public static ToolCatalog CreateWork(
        Workspace workspace,
        TodoList todos,
        IUserPrompt prompt,
        PluginRegistry? registry = null,
        SkillCatalog? skills = null,
        ExternalCatalog? external = null,
        int? bashTimeoutSeconds = WorkspaceLimits.BashTimeoutSeconds,
        PluginCatalog? disk = null,
        ResourceDescriber? imageDescriber = null,
        BackgroundTaskRegistry? backgroundTasks = null,
        IReadOnlyList<string>? disabledBuiltInTools = null,
        IReadOnlyList<ITool>? mcpTools = null,
        IReadOnlyDictionary<ResourceKind, ResourceDescriber>? describers = null,
        IReadOnlyList<ITool>? webTools = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(todos);
        ArgumentNullException.ThrowIfNull(prompt);
        if (!BashTool.IsSupported(bashTimeoutSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(bashTimeoutSeconds),
                bashTimeoutSeconds,
                "Bash timeout must be a positive supported number of seconds, or unlimited.");
        }

        return new ToolCatalog(
            CreateTools(
                workspace,
                todos,
                prompt,
                registry,
                skills,
                external,
                HostToolCatalog.Work,
                bashTimeoutSeconds,
                disk,
                imageDescriber,
                backgroundTasks,
                disabledBuiltInTools,
                mcpTools,
                describers,
                webTools));
    }

    private static IReadOnlyList<ITool> CreateTools(
        Workspace workspace,
        TodoList todos,
        IUserPrompt prompt,
        PluginRegistry? registry,
        SkillCatalog? skills,
        ExternalCatalog? external,
        HostToolCatalog catalog,
        int? bashTimeoutSeconds = WorkspaceLimits.BashTimeoutSeconds,
        PluginCatalog? disk = null,
        ResourceDescriber? imageDescriber = null,
        BackgroundTaskRegistry? backgroundTasks = null,
        IReadOnlyList<string>? disabledBuiltInTools = null,
        IReadOnlyList<ITool>? mcpTools = null,
        IReadOnlyDictionary<ResourceKind, ResourceDescriber>? describers = null,
        IReadOnlyList<ITool>? webTools = null)
    {
        var tools = new List<ITool>(
            (registry ?? PluginRegistry.CreateBuiltIn())
                .CreateTools(workspace, todos, prompt, catalog));
        if (catalog == HostToolCatalog.Work)
        {
            ApplyBashTimeout(tools, workspace, bashTimeoutSeconds);
            if (backgroundTasks is not null)
            {
                tools.Add(new BackgroundBashStartTool(backgroundTasks));
                tools.Add(new BackgroundBashStatusTool(backgroundTasks));
                tools.Add(new BackgroundBashLogsTool(backgroundTasks));
                tools.Add(new BackgroundBashStopTool(backgroundTasks));
            }
        }

        if (webTools is not null)
        {
            tools.AddRange(webTools);
        }

        if (disk is not null)
        {
            tools.AddRange(ToolsFor(catalog, disk.PlanTools, disk.WorkTools));
        }

        if (external is not null)
        {
            tools.AddRange(ToolsFor(catalog, external.PlanTools, external.WorkTools));
        }

        if (mcpTools is not null)
        {
            tools.AddRange(mcpTools);
        }

        if (skills is not null)
        {
            tools.Add(new SkillTool(skills));
        }

        if (imageDescriber is not null)
        {
            tools.Add(new DescribeImageTool(workspace, imageDescriber));
        }

        if (describers is not null)
        {
            foreach (var (kind, describer) in describers)
            {
                tools.Add(new DescribeResourceTool(workspace, kind, describer));
            }
        }

        if (disk is not null && !disk.Replacements.IsEmpty)
        {
            tools = [.. disk.Replacements.Apply(tools, catalog)];
        }

        if (disabledBuiltInTools is { Count: > 0 })
        {
            tools.RemoveAll(tool =>
                BuiltInToolSelection.Includes(disabledBuiltInTools, tool.Definition.Name));
        }

        return tools;
    }

    private static IReadOnlyList<ITool> ToolsFor(
        HostToolCatalog catalog,
        IReadOnlyList<ITool> plan,
        IReadOnlyList<ITool> work) =>
        catalog switch
        {
            HostToolCatalog.Plan => plan,
            HostToolCatalog.Work => work,
            _ => throw new ArgumentOutOfRangeException(nameof(catalog))
        };

    private static void ApplyBashTimeout(
        List<ITool> tools,
        Workspace workspace,
        int? timeoutSeconds)
    {
        for (var index = 0; index < tools.Count; index++)
        {
            if (tools[index] is not BashTool)
            {
                continue;
            }

            tools[index] = new BashTool(workspace, timeoutSeconds);
            return;
        }
    }
}
