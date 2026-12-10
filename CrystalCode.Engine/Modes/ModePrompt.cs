using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Prompts;

namespace CrystalCode.Engine.Modes;

/// <summary>
/// Composes the system text of a custom mode. The body is the mode's own
/// <c>prompt.md</c>. The host appends the environment, skill guidance,
/// instructions, and disabled-tool slots the body does not already name, so a
/// short prompt still receives the workspace facts Plan and Work carry.
/// </summary>
internal static class ModePrompt
{
    private static readonly string[] Slots =
    [
        PromptPlaceholder.Env,
        PromptPlaceholder.Skills,
        PromptPlaceholder.InstructionsSection,
        PromptPlaceholder.DisabledTools,
        PromptPlaceholder.Clock,
        PromptPlaceholder.ApprovalInfo
    ];

    public static string Compose(
        ModeDefinition mode,
        PromptContext context,
        PluginPlaceholderTable? placeholders)
    {
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(context);
        var template = mode.Prompt;
        var names = PromptBinder.GetPlaceholderNames(template);
        var usesSeparateInstructions = names.Contains(PromptPlaceholder.WorkspaceInstructions)
            && !names.Contains(PromptPlaceholder.Instructions)
            && !names.Contains(PromptPlaceholder.InstructionsSection);
        if (usesSeparateInstructions && !names.Contains(PromptPlaceholder.Directories))
        {
            template += "\n\n{{directories}}";
        }

        if (usesSeparateInstructions || names.Contains(PromptPlaceholder.Instructions))
        {
            names.Add(PromptPlaceholder.InstructionsSection);
        }

        if (names.Contains(PromptPlaceholder.SkillGuidance) || names.Contains(PromptPlaceholder.AvailableSkills))
        {
            names.Add(PromptPlaceholder.Skills);
        }

        if (names.Contains(PromptPlaceholder.Date) || names.Contains(PromptPlaceholder.DateTime))
        {
            names.Add(PromptPlaceholder.Clock);
        }

        foreach (var slot in Slots)
        {
            if (!names.Contains(slot))
            {
                template += "\n\n{{" + slot + "}}";
            }
        }

        return PromptBinder.Apply(template, context, placeholders).Trim();
    }
}
