namespace CrystalCode.Connections.Gemini;

internal sealed record GeminiUploadedFile(string Name, Uri Uri, DateTimeOffset? ExpiresAt)
{
    public override string ToString() => nameof(GeminiUploadedFile);
}
