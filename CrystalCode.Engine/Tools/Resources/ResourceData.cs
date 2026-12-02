namespace CrystalCode.Engine.Tools.Resources;

/// <summary>One loaded resource file, its detected MIME type, and its file name.</summary>
internal sealed record ResourceData(string MimeType, ReadOnlyMemory<byte> Data, string FileName);
