using CrystalCode.Plugins.Notifications.Interfaces;

namespace CrystalCode.Engine.Notifications;

internal sealed record PluginNotifierRegistration(
    string DirectoryName,
    string Name,
    IPluginNotifier Notifier);
