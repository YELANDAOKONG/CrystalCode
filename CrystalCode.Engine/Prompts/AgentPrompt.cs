using CrystalCode.Engine.Home;
using CrystalCode.Engine.Plugins;

namespace CrystalCode.Engine.Prompts;

internal static class AgentPrompt
{
    public const string Rules = "You are a child Agent in a parent coding session. Complete only the delegated task. "
        + "You cannot ask the operator, start background shell tasks, or delegate. "
        + "Return a concise report with evidence, changed files, checks performed, and any blockers. "
        + "Do not invent missing facts. Return blockers to the parent. Other Agents share this workspace; "
        + "do not overwrite their changes. Only edit files within the delegated scope.";

    public static string For(string name) => name switch
    {
        "explore" => "Find evidence and exact file paths. You are strictly read-only. Stop once the question is answered.",
        "work" => "Implement the scoped change and verify it. Do not expand the task.",
        "general" => "Solve the bounded task and return the result to the parent.",
        _ => "Complete the delegated task."
    };

    public static string Compose(PromptSet prompts, PromptContext facts, PluginPlaceholderTable placeholders,
        ChildSessionDocument child, bool builtIn, bool parentPlan, string directories)
    {
        var system = string.Empty;
        var usesSeparateSkills = UsesSeparateSkillSlots(child.SystemPrompt);
        if (builtIn)
        {
            var (body, attachments) = facts.Mode == "plan"
                ? (prompts.AgentPlan, prompts.AgentPlanAttachments)
                : child.Agent == "work"
                    ? (prompts.AgentWork, prompts.AgentWorkAttachments)
                    : (prompts.AgentGeneral, prompts.AgentGeneralAttachments);
            system = PromptSet.ComposeWithAttachments(body, attachments, new PromptBinding(facts, Placeholders: placeholders));
            usesSeparateSkills |= UsesSeparateSkillSlots(body) || attachments.Any(UsesSeparateSkillSlots);
        }
        system += "\n\n" + Rules + "\n\n" + PromptBinder.Apply(child.SystemPrompt, facts, placeholders);
        // An overridden or manifest template may omit a slot the built-in templates declare. Add only what is missing.
        system = AppendMissing(system, facts.EnvironmentBlock);
        system = AppendMissing(system, facts.ClockBlock);
        system = AppendMissing(system, facts.ApprovalBlock);
        system += "\n\nParent mode: " + (parentPlan ? "Plan. Inspect and report only." : "Work.");
        system = AppendMissing(system, prompts.Instructions);
        system = AppendMissing(system, directories);
        if (!usesSeparateSkills)
        {
            system = AppendMissing(system, facts.Skills);
        }

        return system;
    }

    private static string AppendMissing(string system, string block) =>
        block.Length == 0 || system.Contains(block, StringComparison.Ordinal)
            ? system
            : system + "\n\n" + block;

    private static bool UsesSeparateSkillSlots(string template)
    {
        var names = PromptBinder.GetPlaceholderNames(template);
        return names.Contains(PromptPlaceholder.SkillGuidance) || names.Contains(PromptPlaceholder.AvailableSkills);
    }
}
