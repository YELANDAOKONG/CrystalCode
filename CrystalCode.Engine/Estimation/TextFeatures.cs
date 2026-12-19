using System.Text;

namespace CrystalCode.Engine.Estimation;

internal sealed class TextFeatures
{
    // Feature units approximate token costs before any per-model calibration.
    internal const int Count = 8;

    private readonly double[] _values = new double[Count];
    private int _previous = -1;
    private int _length;

    public static double[] Measure(string text) => new TextFeatures().Append(text);

    public double[] Append(string text)
    {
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
            _length = _previous == kind ? _length + 1 : 1;
            _values[kind] += kind switch
            {
                0 => (_length - 1) % 5 == 0 ? 1 : 0,
                1 => (_length - 1) % 3 == 0 ? 1 : 0,
                2 => 0.12,
                3 => _length == 1 ? 0.8 : 0.25,
                4 => _length == 1 ? 0.9 : 0.45,
                5 => 1,
                6 => 0.45,
                _ => rune.Utf8SequenceLength * 0.5
            };
            _previous = kind;
        }

        return _values;
    }
}
