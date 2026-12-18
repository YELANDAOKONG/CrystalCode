namespace CrystalCode.Display.Shell;

internal sealed record SessionDetails
{
    internal DateTimeOffset? Started { get; init; }
    internal string ReportedReasoning { get; init; } = "";
    internal int Turns { get; init; }
    internal int ModelCalls { get; init; }
    internal int ToolCalls { get; init; }
    internal string? Approval { get; init; }
    internal string? Extended { get; init; }
    internal string? Compaction { get; init; }
    internal string? Image { get; init; }
    internal string? Audio { get; init; }
    internal string? Video { get; init; }
    internal string? Document { get; init; }
    internal bool Skills { get; init; }
    internal int? Plugins { get; init; }
    internal int? McpServers { get; init; }
    internal int? McpTools { get; init; }
    internal int? External { get; init; }
    internal int WorkTools { get; init; }
    internal int PlanTools { get; init; }
    internal bool GlobalRules { get; init; }
    internal bool ProjectRules { get; init; }
}
