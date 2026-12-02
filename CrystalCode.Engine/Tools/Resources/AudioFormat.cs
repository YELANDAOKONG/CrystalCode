namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Detects the audio formats the audio description model accepts.</summary>
internal static class AudioFormat
{
    public static string? DetectMimeType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 12
            && data[..4].SequenceEqual("RIFF"u8)
            && data.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            return "audio/wav";
        }

        if (data.Length >= 12
            && data[..4].SequenceEqual("FORM"u8)
            && (data.Slice(8, 4).SequenceEqual("AIFF"u8) || data.Slice(8, 4).SequenceEqual("AIFC"u8)))
        {
            return "audio/aiff";
        }

        if (data.StartsWith("fLaC"u8))
        {
            return "audio/flac";
        }

        if (data.StartsWith("OggS"u8))
        {
            return "audio/ogg";
        }

        if (data.Length >= 12 && data.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            var brand = data.Slice(8, 4);
            return brand.SequenceEqual("M4A "u8) || brand.SequenceEqual("M4B "u8) ? "audio/m4a" : null;
        }

        if (data.StartsWith("ID3"u8))
        {
            return "audio/mp3";
        }

        if (data.Length >= 2 && data[0] == 0xff)
        {
            // A frame sync is eleven set bits. An ADTS header has layer bits 00, and MP3 does not.
            if ((data[1] & 0xf6) == 0xf0)
            {
                return "audio/aac";
            }

            if ((data[1] & 0xe0) == 0xe0 && (data[1] & 0x06) != 0)
            {
                return "audio/mp3";
            }
        }

        return null;
    }
}
