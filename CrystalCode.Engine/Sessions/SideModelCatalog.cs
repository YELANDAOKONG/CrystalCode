using Crystal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// The catalog entry a side model request uses: its own model, or the session model.
/// </summary>
internal static class SideModelCatalog
{
    public static ModelSettings Topic(HarnessSettings settings)
    {
        var topic = settings.TopicModel;
        return topic.UsesSessionModel
            ? settings.ActiveModel
            : settings.Catalog.GetModel(new ProviderName(topic.Provider!), topic.Model!);
    }

    public static ModelSettings Pursue(HarnessSettings settings)
    {
        var pursue = settings.PursueModel;
        return pursue.UsesSessionModel
            ? settings.ActiveModel
            : settings.Catalog.GetModel(new ProviderName(pursue.Provider!), pursue.Model!);
    }
}
