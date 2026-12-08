using CrystalCode.Engine.Plugins;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>What the display preference commands need from the session that hosts them.</summary>
internal interface IPreferencesHost : ISettingsHost
{
    /// <summary>Records and saves one verbose preference.</summary>
    void SetVerbose(VerboseTarget target, bool enabled);

    /// <summary>Lists the todos to the front ends.</summary>
    void ShowTodoList();

    /// <summary>Status line fields that loaded plugins contribute.</summary>
    IReadOnlyList<PluginStatusFieldRegistration> PluginStatusFields { get; }
}
