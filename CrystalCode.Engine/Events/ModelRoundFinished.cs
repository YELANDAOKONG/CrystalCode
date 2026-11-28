using Crystal;

namespace CrystalCode.Engine.Events;

/// <summary>Dispatched model request and its tool batch have settled.</summary>
public sealed record ModelRoundFinished(string Reason, TokenUsage? Usage) : SessionEvent;
