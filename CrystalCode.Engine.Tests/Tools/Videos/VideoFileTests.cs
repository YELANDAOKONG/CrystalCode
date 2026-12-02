using CrystalCode.Engine.Tools.Videos;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Videos;

public sealed class VideoFileTests
{
    [Fact]
    public void DetectMimeType_RecognizesTheSupportedContainers()
    {
        Assert.Equal("video/mp4", VideoFile.DetectMimeType([0, 0, 0, 0x18, .. "ftypisom"u8]));
        Assert.Equal("video/mov", VideoFile.DetectMimeType([0, 0, 0, 0x14, .. "ftypqt  "u8]));
        Assert.Equal("video/3gpp", VideoFile.DetectMimeType([0, 0, 0, 0x14, .. "ftyp3gp4"u8]));
        Assert.Equal("video/webm", VideoFile.DetectMimeType([0x1a, 0x45, 0xdf, 0xa3, 0x42, 0x82, 0x84, .. "webm"u8]));
        Assert.Equal("video/avi", VideoFile.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "AVI LIST"u8]));
        Assert.Equal("video/x-flv", VideoFile.DetectMimeType([.. "FLV"u8, 1, 5]));
        Assert.Equal("video/mpeg", VideoFile.DetectMimeType([0, 0, 1, 0xba, 0x44]));
    }

    [Fact]
    public void DetectMimeType_RejectsOtherData()
    {
        Assert.Null(VideoFile.DetectMimeType("plain text"u8));
        Assert.Null(VideoFile.DetectMimeType([0x1a, 0x45, 0xdf, 0xa3, .. "matroska"u8]));
        Assert.Null(VideoFile.DetectMimeType([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8]));
    }
}
