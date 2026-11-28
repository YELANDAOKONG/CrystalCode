using CrystalCode.Engine.Sessions;

namespace CrystalCode.Run;

/// <summary>The process result and the engine facts available at shutdown.</summary>
internal sealed record RunResult(
    int Code,
    string Reason,
    string? PlainStatus = null,
    TurnStopReason? TurnReason = null,
    SessionClosure? Closure = null,
    string? CloseFailure = null);
