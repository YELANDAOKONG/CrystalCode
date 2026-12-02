using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class VideoFormatTests
{
    [Fact]
    public void DetectMimeType_RecognizesTheSupportedContainers()
    {
        Assert.Equal("video/mp4", VideoFormat.DetectMimeType([0, 0, 0, 0x18, .. "ftypisom"u8]));
        Assert.Equal("video/mov", VideoFormat.DetectMimeType([0, 0, 0, 0x14, .. "ftypqt  "u8]));
        Assert.Equal("video/3gpp", VideoFormat.DetectMimeType([0, 0, 0, 0x14, .. "ftyp3gp4"u8]));
        Assert.Equal("video/webm", VideoFormat.DetectMimeType([0x1a, 0x45, 0xdf, 0xa3, 0x42, 0x82, 0x84, .. "webm"u8]));
        Assert.Equal("video/avi", VideoFormat.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "AVI LIST"u8]));
        Assert.Equal("video/x-flv", VideoFormat.DetectMimeType([.. "FLV"u8, 1, 5]));
        Assert.Equal("video/mpeg", VideoFormat.DetectMimeType([0, 0, 1, 0xba, 0x44]));
    }

    [Fact]
    public void DetectMimeType_RejectsOtherData()
    {
        Assert.Null(VideoFormat.DetectMimeType("plain text"u8));
        Assert.Null(VideoFormat.DetectMimeType([0x1a, 0x45, 0xdf, 0xa3, .. "matroska"u8]));
        Assert.Null(VideoFormat.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8]));
    }
}
