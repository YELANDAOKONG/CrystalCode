using System.Text;

namespace CrystalCode.Engine.Estimation;

internal static class TextFeatures
{
    // Feature units approximate token costs before any per-model calibration.
    internal const int Count = 8;

    public static double[] Measure(string text)
    {
        var values = new double[Count];
        var previous = -1;
        var length = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var kind = rune.Value switch
            {
                >= 'a' and <= 'z' or >= 'A' and <= 'Z' => 0,
                >= '0' and <= '9' => 1,
                ' ' or '\t' => 2,
                '\n' or '\r' => 3,
                < 128 => 4,
                >= 0x3400 and <= 0x9fff or >= 0x3040 and <= 0x30ff or >= 0xac00 and <= 0xd7af => 5,
                >= 0x400 and <= 0x6ff => 6,
                _ => 7
            };
            length = previous == kind ? length + 1 : 1;
            values[kind] += kind switch
            {
                0 => (length - 1) % 5 == 0 ? 1 : 0,
                1 => (length - 1) % 3 == 0 ? 1 : 0,
                2 => 0.12,
                3 => length == 1 ? 0.8 : 0.25,
                4 => length == 1 ? 0.9 : 0.45,
                5 => 1,
                6 => 0.45,
                _ => rune.Utf8SequenceLength * 0.5
            };
            previous = kind;
        }

        return values;
    }
}
