namespace CrystalCode.Plugins.Notifications.Interfaces;

/// <summary>
/// Delivers an operator notification inside the plugin process. The host runs
/// it only when <c>operatorNotify.plugin</c> in <c>config.json</c> names it,
/// so registering a notifier does not turn it on.
/// </summary>
public interface IPluginNotifier
{
    /// <summary>
    /// The name <c>operatorNotify.plugin</c> writes. It is 1 to 64 ASCII
    /// letters, digits, hyphens, underscores, or dots, and is compared without case.
    /// </summary>
    string Name { get; }

    /// <summary>Delivers the notice. A returned task that faults or exceeds the time limit counts as a failure.</summary>
    Task NotifyAsync(PluginNotice notice, CancellationToken cancellationToken);
}
