namespace CrystalCode.Engine.Events;

/// <summary>
/// Engine activity reported to the operator, including preparation before inference.
/// </summary>
public enum SessionActivity
{
    Idle,
    LoadingTools,
    LoadingPlugins,
    Compacting,
    NamingTopic,
    WaitingForModel,
    CheckingObjective,
    WaitingForTask,
    Uploading
}
