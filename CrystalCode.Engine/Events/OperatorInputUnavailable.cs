namespace CrystalCode.Engine.Events;

/// <summary>An input request was dismissed because the front end has no operator.</summary>
public sealed record OperatorInputUnavailable(string Source, string? CallId = null) : SessionEvent;
