using System.Collections.Immutable;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Events;

/// <summary>The ordered model choices and selection when /model was requested.</summary>
public sealed record ModelsReported(
    ImmutableArray<ModelSelection> Models,
    ModelSelection Current,
    string Text) : SessionEvent;
