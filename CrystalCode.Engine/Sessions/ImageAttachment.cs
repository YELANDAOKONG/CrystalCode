using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Sessions;

/// <summary>One immutable image attached to a session transcript.</summary>
public sealed record ImageAttachment
{
    public const int MaximumBytes = ResourceFile.MaximumBytes;

    private readonly byte[]? _data;

    public ImageAttachment(int number, string mimeType, ReadOnlyMemory<byte> data)
    {
        if (number <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                "Image number must be positive.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        if (data.IsEmpty)
        {
            throw new ArgumentException("Image data cannot be empty.", nameof(data));
        }

        if (data.Length > ImageAttachment.MaximumBytes)
        {
            throw new ArgumentException(
                "Image data exceeds the 20 MiB host limit.",
                nameof(data));
        }

        var detectedMimeType = ImageFormat.DetectMimeType(data.Span);
        if (detectedMimeType is null)
        {
            throw new ArgumentException(
                "Image data is not a supported PNG, JPEG, GIF, or WebP image.",
                nameof(data));
        }

        if (!string.Equals(mimeType, detectedMimeType, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Image MIME type does not match the image data.",
                nameof(mimeType));
        }

        Number = number;
        MimeType = detectedMimeType;
        _data = data.ToArray();
    }

    public ImageAttachment(int number, string mimeType, Uri uri)
    {
        if (number <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(number),
                number,
                "Image number must be positive.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException("Image URI must be absolute.", nameof(uri));
        }

        if (uri.Scheme is not ("http" or "https")
            || uri.AbsoluteUri.Length > 8192)
        {
            throw new ArgumentException(
                "Image URI must use HTTP(S) and be at most 8192 characters.",
                nameof(uri));
        }

        Number = number;
        MimeType = mimeType;
        Uri = uri;
    }

    internal static ImageAttachment Load(string path, int number)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);
        if (stream.Length == 0)
        {
            throw new InvalidDataException("The image file is empty.");
        }

        if (stream.Length > MaximumBytes)
        {
            throw new InvalidDataException("The image file exceeds the 20 MiB host limit.");
        }

        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        var mimeType = ImageFormat.DetectMimeType(data)
            ?? throw new InvalidDataException($"The file is not a supported {ImageFormat.SupportedFormats}.");
        return new ImageAttachment(number, mimeType, data);
    }

    public int Number { get; }

    public string MimeType { get; }

    public ReadOnlyMemory<byte>? Data => _data?.ToArray();

    public Uri? Uri { get; }

    /// <summary>Bytes held inline. Zero for a remote image.</summary>
    public int ByteCount => _data?.Length ?? 0;

    public string Marker => $"[Image #{Number}]";

    public string TrustedMarker => AttachmentMarkerText.TagImage(Number);

    public bool Equals(ImageAttachment? other) =>
        other is not null
        && Number == other.Number
        && string.Equals(MimeType, other.MimeType, StringComparison.Ordinal)
        && Equals(Uri, other.Uri)
        && ((_data is null && other._data is null)
            || (_data is not null
                && other._data is not null
                && _data.AsSpan().SequenceEqual(other._data)));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Number);
        hash.Add(MimeType, StringComparer.Ordinal);
        hash.Add(Uri);
        foreach (var value in _data ?? [])
        {
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}
