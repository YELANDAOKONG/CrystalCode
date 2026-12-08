namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the pursue settings commands need from the session that hosts them.</summary>
internal interface IPursueSettingsHost : ISettingsHost
{
    void ShowStatus();
}
