namespace CrystalCode.Engine.Tools.Videos;

/// <summary>One loaded video file and its detected MIME type.</summary>
internal sealed record VideoData(string MimeType, ReadOnlyMemory<byte> Data);
