namespace CrystalCode.Engine.Prompts;

/// <summary>
/// Host-resolved placeholder names for prompt templates.
/// Syntax: <c>{{name}}</c> (case-insensitive, optional surrounding whitespace).
/// </summary>
public static class PromptPlaceholder
{
    public const string Env = "env";

    public const string Clock = "clock";

    public const string SessionBlock = "session";

    public const string ApprovalInfo = "approval_info";

    public const string ModelInfo = "model_info";

    public const string Skills = "skills";

    public const string SkillGuidance = "skill_guidance";

    public const string AvailableSkills = "available_skills";

    public const string Instructions = "instructions";

    public const string WorkspaceInstructions = "workspace_instructions";

    public const string InstructionsSection = "instructions_section";

    public const string Directories = "directories";

    public const string Workspace = "workspace";

    public const string IsGitRepo = "is_git_repo";

    public const string GitRoot = "git_root";

    public const string Platform = "platform";

    public const string Date = "date";

    public const string DateTime = "datetime";

    public const string Time = "time";

    public const string Os = "os";

    public const string Architecture = "architecture";

    public const string Provider = "provider";

    public const string Model = "model";

    public const string ModelLine = "model_line";

    public const string Mode = "mode";

    public const string ProductName = "product_name";

    public const string SessionId = "session_id";

    public const string Approval = "approval";

    public const string DisabledTools = "disabled_tools";

    public const string Conversation = "conversation";

    public const string ToolName = "tool_name";

    public const string ToolArguments = "tool_arguments";

    public const string HostRisk = "host_risk";

    public const string HostAuthority = "host_authority";

    public const string ClassificationSummary = "classification_summary";

    public const string PrimaryReview = "primary_review";

    public const string PrimaryReviewOutcome = "primary_review_outcome";

    public const string PrimaryReviewRiskLevel = "primary_review_risk_level";

    public const string PrimaryReviewUserAuthorization = "primary_review_user_authorization";

    public const string PrimaryReviewRationale = "primary_review_rationale";

    public const string PriorSummarySection = "prior_summary_section";

    public const string SummaryTask = "summary_task";

    public const string OutputTemplate = "output_template";

    public const string TodosSection = "todos_section";

    public const string Question = "question";

    public const string ResourceQuestion = "resource_question";

    public const string ResourceKind = "resource_kind";

    public const string ResourceDefaultRequest = "resource_default_request";

    public const string Objective = "objective";

    public const string ModeName = "mode_name";

    public const string VerdictFormat = "verdict_format";

    public const string Reason = "reason";

    public const string NextStep = "next_step";

    public const string RemainingContinuations = "remaining_continuations";

    public const string Resumed = "resumed";

    public static IReadOnlyList<string> All { get; } =
    [
        Env,
        Clock,
        SessionBlock,
        ApprovalInfo,
        ModelInfo,
        Skills,
        SkillGuidance,
        AvailableSkills,
        Instructions,
        WorkspaceInstructions,
        InstructionsSection,
        Directories,
        Workspace,
        IsGitRepo,
        GitRoot,
        Platform,
        Date,
        DateTime,
        Time,
        Os,
        Architecture,
        Provider,
        Model,
        ModelLine,
        Mode,
        ProductName,
        SessionId,
        Approval,
        DisabledTools,
        Conversation,
        ToolName,
        ToolArguments,
        HostRisk,
        HostAuthority,
        ClassificationSummary,
        PrimaryReview,
        PrimaryReviewOutcome,
        PrimaryReviewRiskLevel,
        PrimaryReviewUserAuthorization,
        PrimaryReviewRationale,
        PriorSummarySection,
        SummaryTask,
        OutputTemplate,
        TodosSection,
        Question,
        ResourceQuestion,
        ResourceKind,
        ResourceDefaultRequest,
        Objective,
        ModeName,
        VerdictFormat,
        Reason,
        NextStep,
        RemainingContinuations,
        Resumed
    ];
}
