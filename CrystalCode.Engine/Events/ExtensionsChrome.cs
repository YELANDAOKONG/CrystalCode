namespace CrystalCode.Engine.Events;

/// <summary>
/// Enabled plugin, skill, external-tool, and provider-native counts for this
/// session. Each boolean is that category's switch for the current session;
/// a count is the loaded entries and is reported while its switch is off too,
/// so a front end can show <c>-</c> for a disabled category instead of a
/// misleading loaded count. <see cref="ExternalTools"/> counts loaded tools,
/// not tool-set directories. Provider-native counts follow the active
/// provider/model configuration while that provider stays enabled.
/// </summary>
public sealed record ExtensionsChrome(
    bool PluginsEnabled,
    int Plugins,
    bool SkillsEnabled,
    int Skills,
    bool ExternalToolsEnabled,
    int ExternalTools,
    bool NativeToolsEnabled,
    int NativeTools);
