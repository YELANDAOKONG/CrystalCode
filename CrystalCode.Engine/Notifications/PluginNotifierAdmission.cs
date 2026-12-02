using CrystalCode.Engine.Configuration;
using CrystalCode.Plugins.Notifications.Interfaces;

namespace CrystalCode.Engine.Notifications;

internal static class PluginNotifierAdmission
{
    internal static void Add(
        string directoryName,
        IEnumerable<IPluginNotifier> notifiers,
        List<PluginNotifierRegistration> registrations,
        IList<string> notes)
    {
        foreach (var notifier in notifiers)
        {
            try
            {
                var name = notifier?.Name;
                if (!OperatorNotifySettings.IsPluginName(name))
                {
                    notes.Add($"Plugin '{directoryName}' omitted a notifier with an invalid name.");
                    continue;
                }

                if (registrations.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    notes.Add($"Plugin '{directoryName}' omitted duplicate notifier '{name}'.");
                    continue;
                }

                registrations.Add(new PluginNotifierRegistration(directoryName, name!, notifier!));
            }
            catch (Exception)
            {
                notes.Add($"Plugin '{directoryName}' omitted a notifier because registration failed.");
            }
        }
    }
}
