using CrystalCode.Engine.Tools.Shell;

namespace CrystalCode.Engine.Events;

/// <summary>Task state and the newest log suffix ending at Task.LogEndOffset.</summary>
public sealed record BackgroundTaskChanged(BackgroundTaskSnapshot Task, string Text) : SessionEvent;
