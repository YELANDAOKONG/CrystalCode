using CrystalCode.Engine.Sessions;

namespace CrystalCode.Bridge.Prompts;

/// <summary>The ordered parts of an ACP prompt and any attachment warnings.</summary>
internal sealed record PromptReadResult(SessionContent Content, IReadOnlyList<string> Warnings);
