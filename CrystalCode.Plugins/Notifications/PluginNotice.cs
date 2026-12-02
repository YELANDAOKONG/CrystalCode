namespace CrystalCode.Plugins.Notifications;

/// <summary>One moment when the session waits for the operator.</summary>
public sealed record PluginNotice
{
    public PluginNotice(
        string eventName,
        string text,
        IReadOnlyDictionary<string, string> fields,
        string workspace,
        string session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(session);
        EventName = eventName;
        Text = text;
        Fields = fields.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);
        Workspace = workspace;
        Session = session;
    }

    /// <summary><c>approval</c>, <c>question</c>, <c>turn</c>, or <c>test</c>.</summary>
    public string EventName { get; }

    /// <summary>One plain line, such as <c>Approval needed: Run bash: git push</c>.</summary>
    public string Text { get; }

    /// <summary>
    /// The extra values of the event, keyed by the suffix after
    /// <c>CRYSTAL_NOTIFY_</c> that a notification command would receive, such
    /// as <c>TOOL</c> or <c>STOP</c>. Each value is one bounded line.
    /// </summary>
    public IReadOnlyDictionary<string, string> Fields { get; }

    public string Workspace { get; }

    public string Session { get; }

    public override string ToString() => nameof(PluginNotice);
}
