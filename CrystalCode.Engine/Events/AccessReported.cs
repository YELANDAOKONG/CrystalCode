using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Events;

/// <summary>Directory rules requested by <c>/access</c> or <c>/access default</c>.</summary>
public sealed record AccessReported(AccessListing Listing) : SessionEvent;
