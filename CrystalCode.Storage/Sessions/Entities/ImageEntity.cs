using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>
/// An image a transcript marker refers to. The bytes live in the media store;
/// this row keeps the hash that finds them, or the remote address.
/// </summary>
public sealed class ImageEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string ChildId { get; set; } = string.Empty;

    public int Position { get; set; }

    public int Number { get; set; }

    public string MimeType { get; set; } = string.Empty;

    public string? ContentHash { get; set; }

    public string? Uri { get; set; }
}
