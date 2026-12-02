using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class DocumentFormatTests
{
    [Fact]
    public void DetectMimeType_RecognizesPdfAndUtf8Text()
    {
        Assert.Equal("application/pdf", DocumentFormat.DetectMimeType([.. "%PDF-1.4"u8, 0x0a, 0xff]));
        Assert.Equal("text/plain", DocumentFormat.DetectMimeType("line one\r\n\tline two"u8));
        Assert.Equal("text/plain", DocumentFormat.DetectMimeType("日本語 text"u8));
        Assert.Equal("text/plain", DocumentFormat.DetectMimeType([0xef, 0xbb, 0xbf, .. "bom"u8]));
    }

    [Fact]
    public void DetectMimeType_RejectsBinaryAndInvalidUtf8()
    {
        Assert.Null(DocumentFormat.DetectMimeType([0x00, 0x01, 0x02]));
        Assert.Null(DocumentFormat.DetectMimeType([0xff, 0xfe, 0x41]));
        Assert.Null(DocumentFormat.DetectMimeType([0x89, .. "PNG"u8, 0x0d, 0x0a, 0x1a, 0x0a]));
        Assert.Null(DocumentFormat.DetectMimeType([.. "text"u8, 0x00]));
    }
}
