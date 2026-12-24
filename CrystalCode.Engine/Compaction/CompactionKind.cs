namespace CrystalCode.Engine.Compaction;

/// <summary>
/// Whether compaction wrote a summary, only pruned old tool output, found nothing to fold, or could not reduce further.
/// </summary>
public sealed record CompactionKind
{
    public static CompactionKind Applied { get; } = new("applied");

    public static CompactionKind Pruned { get; } = new("pruned");

    public static CompactionKind Unchanged { get; } = new("unchanged");

    public static CompactionKind Exhausted { get; } = new("exhausted");

    public CompactionKind(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim().ToLowerInvariant();
    }

    public string Value { get; }

    public override string ToString() => Value;
}
