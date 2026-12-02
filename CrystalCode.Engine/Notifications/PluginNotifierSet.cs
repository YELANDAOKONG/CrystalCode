namespace CrystalCode.Engine.Notifications;

/// <summary>
/// The plugin notifiers of one plugin load, and which of them failed. A
/// reload builds a new set, so a disabled notifier returns with its plugin.
/// </summary>
internal sealed class PluginNotifierSet
{
    private readonly Dictionary<string, PluginNotifierRegistration> _byName =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public PluginNotifierSet(IEnumerable<PluginNotifierRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        foreach (var registration in registrations)
        {
            _byName.TryAdd(registration.Name, registration);
        }
    }

    public static PluginNotifierSet Empty { get; } = new([]);

    public bool Contains(string name) => _byName.ContainsKey(name);

    /// <summary>The usable notifier with this name, or null when it is missing or was disabled.</summary>
    public PluginNotifierRegistration? Find(string name)
    {
        lock (_gate)
        {
            return _byName.TryGetValue(name, out var registration) && !_disabled.Contains(registration.Name)
                ? registration
                : null;
        }
    }

    /// <summary>Returns true the first time a notifier is disabled.</summary>
    public bool Disable(PluginNotifierRegistration registration)
    {
        lock (_gate)
        {
            return _disabled.Add(registration.Name);
        }
    }
}
