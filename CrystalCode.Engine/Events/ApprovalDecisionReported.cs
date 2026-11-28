namespace CrystalCode.Engine.Events;

/// <summary>One stage of the policy decision, without tool arguments or reviewer text.</summary>
public sealed record ApprovalDecisionReported(string CallId, string Stage, string Outcome, string Reason) : SessionEvent;
