namespace CrystalCode.Plugins.Hooks;

/// <summary>Which model call a hook is seeing.</summary>
public enum PluginModelPurpose
{
    Work,
    Plan,
    Side,
    Compaction,
    Review,
    ExtendedReview,
    TopicNaming,
    ResourceDescription,
    Pursue,
    PursueCompaction,
    PluginClient
}
