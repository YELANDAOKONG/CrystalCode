using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class AudioFormatTests
{
    [Fact]
    public void DetectMimeType_RecognizesTheSupportedFormats()
    {
        Assert.Equal("audio/wav", AudioFormat.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8]));
        Assert.Equal("audio/aiff", AudioFormat.DetectMimeType([.. "FORM"u8, 0, 0, 0, 0, .. "AIFFCOMM"u8]));
        Assert.Equal("audio/flac", AudioFormat.DetectMimeType([.. "fLaC"u8, 0, 0]));
        Assert.Equal("audio/ogg", AudioFormat.DetectMimeType([.. "OggS"u8, 0, 2]));
        Assert.Equal("audio/m4a", AudioFormat.DetectMimeType([0, 0, 0, 0x20, .. "ftypM4A "u8]));
        Assert.Equal("audio/mp3", AudioFormat.DetectMimeType([.. "ID3"u8, 4, 0, 0]));
        Assert.Equal("audio/mp3", AudioFormat.DetectMimeType([0xff, 0xfb, 0x90, 0x00]));
        Assert.Equal("audio/aac", AudioFormat.DetectMimeType([0xff, 0xf1, 0x50, 0x80]));
    }

    [Fact]
    public void DetectMimeType_RejectsOtherData()
    {
        Assert.Null(AudioFormat.DetectMimeType("plain text"u8));
        Assert.Null(AudioFormat.DetectMimeType([0, 0, 0, 0x18, .. "ftypisom"u8]));
        Assert.Null(AudioFormat.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "AVI LIST"u8]));
        Assert.Null(AudioFormat.DetectMimeType([0xff]));
    }
}
