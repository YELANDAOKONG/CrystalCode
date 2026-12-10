using System.Text;

using CrystalCode.Engine.Prompts;

namespace CrystalCode.Engine.Sessions.Exports;

/// <summary>
/// Writes built-in prompt templates for operator customization.
/// </summary>
public static class PromptTemplateExport
{
    public static IReadOnlyList<string> Write(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        (string Name, string Text)[] files =
        [
            ("work.md", WorkPrompt.Text),
            ("plan.md", PlanPrompt.Text),
            ("review.md", ApprovalReviewPrompt.SystemText),
            ("topic.md", TopicNamingPrompt.Text),
            ("review.user.md", ApprovalReviewPrompt.UserTemplate),
            ("review.extended.md", ExtendedApprovalPrompt.SystemText),
            ("review.extended.user.md", ExtendedApprovalPrompt.UserTemplate),
            ("compaction.system.md", CompactionPrompt.SystemText),
            ("compaction.user.md", CompactionPrompt.UserTemplate),
            ("image.system.md", ImageDescriptionPrompt.SystemText),
            ("image.user.md", ImageDescriptionPrompt.UserTemplate),
            .. ResourceDescriptionPrompt.BuiltIns.SelectMany(prompt => new[]
            {
                (prompt.SystemName + ".md", prompt.SystemTemplate),
                (prompt.UserName + ".md", prompt.UserTemplate)
            }),
            ("pursue.system.md", PursuePrompt.SystemText),
            ("pursue.user.md", PursuePrompt.UserTemplate),
            ("pursue.continue.md", PursuePrompt.ContinueTemplate),
            ("placeholders.md", RenderPlaceholderGuide()),
            (Path.Combine(PromptNames.AgentsDirectory, "general.md"), AgentGeneralPrompt.Text),
            (Path.Combine(PromptNames.AgentsDirectory, "work.md"), AgentWorkPrompt.Text),
            (Path.Combine(PromptNames.AgentsDirectory, "plan.md"), AgentPlanPrompt.Text)
        ];

        var written = new List<string>();
        foreach (var (name, text) in files)
        {
            var path = Path.Combine(directory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, Encoding.UTF8);
            written.Add(path);
        }

        return written;
    }

    private static string RenderPlaceholderGuide() =>
        """
        # Crystal Code prompt placeholders

        Syntax: {{name}} (case-insensitive). Unknown names are left unchanged.

        ## Session

        - {{env}}
        - {{clock}} — local date in a `<clock>` block
        - {{session}}
        - {{approval_info}}
        - {{model_info}}
        - {{skills}}
        - {{skill_guidance}} — guidance on using the skill tool
        - {{available_skills}} — available skill names and descriptions
        - {{instructions}}
        - {{workspace_instructions}} — merged instruction files
        - {{instructions_section}}
        - {{directories}}
        - {{workspace}}
        - {{is_git_repo}}
        - {{git_root}}
        - {{platform}}
        - {{os}}
        - {{architecture}}
        - {{date}} — local date
        - {{datetime}} — local date and time to the second with a UTC offset
        - {{time}} — local time to the second with a UTC offset
        - {{provider}}
        - {{model}}
        - {{model_line}}
        - {{mode}}
        - {{product_name}}
        - {{session_id}}
        - {{approval}}
        - {{disabled_tools}}

        ## Review user

        - {{conversation}}
        - {{tool_name}}
        - {{tool_arguments}}
        - {{host_risk}}
        - {{host_authority}}
        - {{classification_summary}}

        ## Extended review user

        The Review user names above, plus:

        - {{primary_review}}
        - {{primary_review_outcome}}
        - {{primary_review_risk_level}}
        - {{primary_review_user_authorization}}
        - {{primary_review_rationale}}

        ## Compaction user

        - {{conversation}}
        - {{prior_summary_section}}
        - {{summary_task}}
        - {{output_template}}
        - {{todos_section}}

        ## Pursue user

        - {{objective}}
        - {{conversation}}
        - {{mode_name}}

        ## Pursue system

        - {{verdict_format}}

        ## Pursue continue

        - {{objective}}
        - {{reason}}
        - {{next_step}}
        - {{remaining_continuations}}
        - {{resumed}}

        ## Resource description user

        Image, audio, video, and document user templates use:

        - {{question}}
        - {{resource_question}} — the supplied question text
        - {{resource_kind}} — image, audio, video, or document
        - {{resource_default_request}} — the default description request for that resource kind

        A loaded plugin may add further names. Those names are not listed here.
        The host rejects a name it already owns.
        """;
}
