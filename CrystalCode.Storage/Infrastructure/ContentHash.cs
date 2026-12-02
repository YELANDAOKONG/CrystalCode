namespace CrystalCode.Storage.Infrastructure;

/// <summary>
/// Builds a stable 64-bit digest of a row's content. It is stored next to
/// ordered rows so a later save can find the first row that changed without
/// reading the rows back. It detects edits to the caller's own data and is not
/// a security boundary, so it uses FNV-1a: the same value in every process, and
/// cheap enough to run over every row of a long transcript on each save.
/// Each value carries a presence marker and its length, so two different field
/// sequences never feed the same stream.
/// </summary>
public sealed class ContentHash
{
    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;
    private const ulong Absent = 0x100;
    private const ulong Present = 0x101;

    private ulong _state = OffsetBasis;

    public ContentHash Add(string? value)
    {
        if (value is null)
        {
            Mix(Absent);
            return this;
        }

        Mix(Present);
        Mix((ulong)value.Length);
        var state = _state;
        foreach (var character in value)
        {
            state = (state ^ character) * Prime;
        }

        _state = state;
        return this;
    }

    public ContentHash Add(long? value)
    {
        if (value is null)
        {
            Mix(Absent);
            return this;
        }

        Mix(Present);
        Mix((ulong)value.Value);
        return this;
    }

    public ContentHash Add(bool value) => Add(value ? 1L : 0L);

    public ContentHash Add(DateTimeOffset value) => Add(value.UtcTicks);

    public ContentHash Add(ReadOnlySpan<byte> value)
    {
        Mix(Present);
        Mix((ulong)value.Length);
        var state = _state;
        foreach (var data in value)
        {
            state = (state ^ data) * Prime;
        }

        _state = state;
        return this;
    }

    public ContentHash AddAbsent()
    {
        Mix(Absent);
        return this;
    }

    public long Complete() => unchecked((long)_state);

    // A 64-bit value goes in as eight bytes so it avalanches like text does.
    private void Mix(ulong value)
    {
        var state = _state;
        for (var shift = 0; shift < 64; shift += 8)
        {
            state = (state ^ ((value >> shift) & 0xFF)) * Prime;
        }

        _state = state;
    }
}
