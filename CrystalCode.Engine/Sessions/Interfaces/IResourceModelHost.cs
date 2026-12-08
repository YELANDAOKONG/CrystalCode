using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the resource model commands need from the session that hosts them.</summary>
internal interface IResourceModelHost : ISettingsHost
{
    /// <summary>Drops the describer client built for the previous model of <paramref name="kind"/>.</summary>
    void ReleaseDescriptionClient(ResourceKind kind);
}
