namespace CrystalCode.Engine.Events;

/// <summary>Usage and limits of the live shared turn budget. Unlimited or idle counts are absent.</summary>
public sealed record TurnBudgetChanged((int Used, int Limit)? Model, (int Used, int Limit)? Tool) : SessionEvent;
