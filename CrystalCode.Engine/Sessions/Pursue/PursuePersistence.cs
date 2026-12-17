using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Sessions.Pursue;

internal static class PursuePersistence
{
    public static PursueDocument? Write(PursueState? pursuit) =>
        pursuit is { } state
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
    public static PursueState? Read(PursueDocument? document)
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
}
