using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Engine.Launch;

/// <summary>
/// A validated launch: the settings, workspace, saved session, mode, and
/// directory rules a front end hands to <see cref="CodingSession.Create"/>.
/// </summary>
/// <param name="Settings">Live settings with launch overrides applied.</param>
/// <param name="Persisted">The disk baseline later preference saves start from.</param>
/// <param name="Mode">The launch mode name, or null to keep a resumed mode.</param>
/// <param name="Notes">Plain-text notes, such as an unavailable thinking gear.</param>
/// <param name="AdditionalRoots">
/// Canonical write roots outside the workspace that replace every outside
/// rule, or null to keep the saved and default rules.
/// </param>
/// <param name="Forked">
/// <paramref name="Resume"/> is a new branch of a saved session. Like
/// <c>/fork</c>, it seeds this workspace's directory defaults instead of
/// keeping saved rules.
/// </param>
public sealed record SessionLaunch(
    CrystalHome Home,
    DiskSettingsStore SettingsStore,
    CredentialStore Credentials,
    HarnessSettings Settings,
    HarnessSettings Persisted,
    string Workspace,
    SessionDocument? Resume,
    string? Mode,
    IReadOnlyList<DirectoryAccess> Access,
    IReadOnlyList<string> Notes,
    IReadOnlyList<DirectoryAccess>? AdditionalRoots = null,
    bool Forked = false)
{
    public SessionSource Source { get; init; } = SessionSource.Terminal;

    internal Func<IReadOnlyList<IWebSearchBackend>>? CreateSearchBackends { get; init; }

    public CodingSession CreateSession(SessionFrontEnd frontEnd, PluginRegistry plugins)
    {
        ArgumentNullException.ThrowIfNull(frontEnd);
        ArgumentNullException.ThrowIfNull(plugins);
        return CodingSession.Create(
            Settings,
            SettingsStore,
            Credentials,
            Home,
            Workspace,
            frontEnd,
            plugins,
            Resume,
            Persisted,
            Access,
            AdditionalRoots,
            Forked,
            builtInSearchBackends: CreateSearchBackends?.Invoke(),
            source: Source);
    }
}
