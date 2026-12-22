using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Questions;
using CrystalCode.Engine.Tools.Shell;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Plugins;

/// <summary>
/// Built-in Plan/Work tools registered on the plugin table.
/// </summary>
public sealed class WorkspaceToolsPlugin : IPlugin
{
    public string Name => "workspace";

    public PluginContribution Contribute() =>
        new(
            tools:
            [
                new FactoryToolContribution(
                    ReadTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new ReadTool(workspace)),
                new FactoryToolContribution(
                    MultiReadTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new MultiReadTool(workspace)),
                new FactoryToolContribution(
                    ListTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new ListTool(workspace)),
                new FactoryToolContribution(
                    TreeTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new TreeTool(workspace)),
                new FactoryToolContribution(
                    GlobTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new GlobTool(workspace)),
                new FactoryToolContribution(
                    GrepTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new GrepTool(workspace)),
                new FactoryToolContribution(
                    SearchTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (workspace, _, _) => new SearchTool(workspace)),
                new FactoryToolContribution(
                    TodoWriteTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (_, todos, _) => new TodoWriteTool(todos)),
                new FactoryToolContribution(
                    TodoReadTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (_, todos, _) => new TodoReadTool(todos)),
                new FactoryToolContribution(
                    QuestionTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (_, _, prompt) => new QuestionTool(prompt)),
                new FactoryToolContribution(
                    WaitTool.ToolName,
                    HostToolCatalogs.PlanAndWork,
                    (_, _, _) => new WaitTool()),
                new FactoryToolContribution(
                    EditTool.ToolName,
                    HostToolCatalogs.Work,
                    (workspace, _, _) => new EditTool(workspace)),
                new FactoryToolContribution(
                    MultiEditTool.ToolName,
                    HostToolCatalogs.Work,
                    (workspace, _, _) => new MultiEditTool(workspace)),
                new FactoryToolContribution(
                    WriteTool.ToolName,
                    HostToolCatalogs.Work,
                    (workspace, _, _) => new WriteTool(workspace)),
                new FactoryToolContribution(
                    ApplyPatchTool.ToolName,
                    HostToolCatalogs.Work,
                    (workspace, _, _) => new ApplyPatchTool(workspace)),
                new FactoryToolContribution(
                    BashTool.ToolName,
                    HostToolCatalogs.Work,
                    (workspace, _, _) => new BashTool(workspace))
            ]);
}
