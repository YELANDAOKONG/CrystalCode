using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CrystalCode.Storage.Infrastructure;

/// <summary>
/// Stores a <see cref="DateTimeOffset"/> as its UTC tick count, so the column is
/// an integer that sorts and compares without parsing text.
/// </summary>
public sealed class UtcTicksConverter : ValueConverter<DateTimeOffset, long>
{
    public UtcTicksConverter()
        : base(
            static value => value.UtcTicks,
            static ticks => new DateTimeOffset(ticks, TimeSpan.Zero))
    {
    }
}
