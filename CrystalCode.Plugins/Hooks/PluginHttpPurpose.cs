namespace CrystalCode.Plugins.Hooks;

/// <summary>Why the host requested model inference.</summary>
public enum PluginHttpPurpose
{
    Turn,
    Compaction,
    Review,
    ExtendedReview,
    SideQuestion,
    TopicNaming,
    ResourceDescription,
    Pursue,
    PursueCompaction,
    PluginClient
}
