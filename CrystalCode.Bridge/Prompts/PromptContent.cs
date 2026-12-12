using System.Text.Json;

using CrystalCode.Bridge.Transport;
using CrystalCode.Bridge.Wire;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Bridge.Prompts;

/// <summary>Maps ACP blocks to ordered session content and stages usable media.</summary>
internal static class PromptContent
{
    private const int MaximumValueCharacters = 512;

    private const int MaximumResourceCharacters = 1_000_000;

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    public static async Task<PromptReadResult> ReadAsync(
        JsonElement prompt,
        Func<ReadOnlyMemory<byte>, Task<PromptAttachmentResult>> attach,
        Func<string, Task<PromptAttachmentResult>>? attachFile = null,
        Func<ResourceKind, ReadOnlyMemory<byte>, string?, Task<PromptAttachmentResult>>? attachResource = null,
        Func<ResourceKind, string, Task<PromptAttachmentResult>>? attachResourceFile = null,
        Func<SessionAttachmentPart, Task<bool>>? claimDraft = null)
    {
        ArgumentNullException.ThrowIfNull(attach);
        attachFile ??= static _ => Task.FromResult(new PromptAttachmentResult(null, string.Empty));
        if (prompt.ValueKind != JsonValueKind.Array)
        {
            throw JsonRpcException.InvalidParams("prompt must be an array of content blocks.");
        }

        if (attachResource is null && prompt.EnumerateArray().Any(static block => block.ValueKind == JsonValueKind.Object
                && block.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && type.GetString() == "audio"))
        {
            // Checked first, so an audio prompt attaches nothing.
            throw JsonRpcException.InvalidParams("Audio input is not supported.");
        }

        var parts = new List<SessionContentPart>();
        var warnings = new List<string>();
        foreach (var block in prompt.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object
                || !block.TryGetProperty("type", out var typeElement)
                || typeElement.ValueKind != JsonValueKind.String)
            {
                throw JsonRpcException.InvalidParams("Each content block needs a type.");
            }

            var part = typeElement.GetString() switch
            {
                "text" => new SessionTextPart(Untrusted(JsonParams.RequiredString(block, "text"))),
                "image" => await ImageAsync(JsonParams.RequiredString(block, "data"), attach, warnings),
                "audio" => await AudioAsync(block, attachResource!),
                "resource" => await ResourceAsync(block, attach, warnings, attachResource),
                "resource_link" => await LinkAsync(block, attachFile, warnings, attachResourceFile, claimDraft),
                _ => throw JsonRpcException.InvalidParams("Unsupported content block type.")
            };
            if (part is SessionTextPart text)
            {
                if (text.Text.Length == 0)
                {
                    continue;
                }

                if (parts.LastOrDefault() is SessionTextPart previous)
                {
                    parts[^1] = new SessionTextPart(previous.Text + "\n\n" + text.Text);
                    continue;
                }
            }

            parts.Add(part);
        }

        return new PromptReadResult(new SessionContent(parts), warnings);
    }

    private static async Task<SessionContentPart> ImageAsync(
        string base64,
        Func<ReadOnlyMemory<byte>, Task<PromptAttachmentResult>> attach,
        List<string> warnings)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return NotAttached("the data is not valid base64", warnings);
        }

        return await AttachAsync(bytes, attach, warnings);
    }

    private static async Task<SessionContentPart> AttachAsync(
        byte[] bytes,
        Func<ReadOnlyMemory<byte>, Task<PromptAttachmentResult>> attach,
        List<string> warnings)
    {
        var result = await attach(bytes);
        return result.Attachment is { } attachment ? attachment : NotAttached(result.Error, warnings);
    }

    private static SessionTextPart NotAttached(string reason, List<string> warnings)
    {
        var line = OneLine(reason.TrimEnd('.'));
        warnings.Add("Image not attached: " + line + ".");
        return new SessionTextPart("[Image not attached: " + line + "]");
    }

    private static async Task<SessionContentPart> AudioAsync(
        JsonElement block,
        Func<ResourceKind, ReadOnlyMemory<byte>, string?, Task<PromptAttachmentResult>> attach)
    {
        var data = DecodeResource(JsonParams.RequiredString(block, "data"), "audio.data", ResourceKinds.MaximumSessionUploadBytes);
        var result = await attach(ResourceKind.Audio, data, null);
        return result.Attachment ?? throw JsonRpcException.InvalidParams(result.Error);
    }

    private static byte[] DecodeResource(string base64, string field, int limit)
    {
        if (base64.Length > ((limit + 2) / 3) * 4)
        {
            throw JsonRpcException.InvalidParams(FormattableString.Invariant($"The resource exceeds the attachment limit of {limit} bytes."));
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw JsonRpcException.InvalidParams(field + " is not valid base64.");
        }
    }

    private static async Task<SessionContentPart> ResourceAsync(
        JsonElement block,
        Func<ReadOnlyMemory<byte>, Task<PromptAttachmentResult>> attach,
        List<string> warnings,
        Func<ResourceKind, ReadOnlyMemory<byte>, string?, Task<PromptAttachmentResult>>? attachResource)
    {
        if (!block.TryGetProperty("resource", out var resource) || resource.ValueKind != JsonValueKind.Object)
        {
            throw JsonRpcException.InvalidParams("resource needs a resource object.");
        }

        var uri = JsonParams.RequiredString(resource, "uri");
        var mimeType = JsonParams.OptionalString(resource, "mimeType");
        var heading = Heading(uri);
        if (resource.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String)
        {
            var text = textElement.GetString()!;
            if (attachResource is not null && mimeType == "text/plain")
            {
                var byteCount = System.Text.Encoding.UTF8.GetByteCount(text);
                if (byteCount > ResourceKinds.MaximumSessionUploadBytes)
                {
                    throw JsonRpcException.InvalidParams("The document exceeds the 100 MB session upload limit.");
                }

                var result = await attachResource(ResourceKind.Document, System.Text.Encoding.UTF8.GetBytes(text), heading);
                if (result.Attachment is { } attachment)
                {
                    return attachment;
                }

                if (byteCount > ResourceKinds.MaximumAttachmentBytes)
                {
                    throw JsonRpcException.InvalidParams(result.Error);
                }
            }

            return new SessionTextPart(Fenced(heading, mimeType, text));
        }

        var blob = JsonParams.RequiredString(resource, "blob");
        var kind = ResourceKind.Image;
        var isImage = mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
        var isResource = !isImage && attachResource is not null && ResourceKinds.TryIdentifyAttachment(mimeType, heading, out kind);
        var bytes = DecodeResource(blob, "resource.blob",
            isResource ? ResourceKinds.MaximumSessionUploadBytes : ResourceKinds.MaximumAttachmentBytes);

        if (isImage)
        {
            return await AttachAsync(bytes, attach, warnings);
        }

        if (isResource)
        {
            var result = await attachResource!(kind, bytes, heading);
            if (result.Attachment is { } attachment)
            {
                return attachment;
            }

            if (bytes.Length > ResourceKinds.MaximumAttachmentBytes)
            {
                throw JsonRpcException.InvalidParams(result.Error);
            }

            if (!IsTextMime(mimeType))
            {
                warnings.Add(ResourceKinds.Title(kind) + " not attached: " + OneLine(result.Error));
            }
        }

        if (IsTextMime(mimeType) && TryUtf8(bytes, out var decoded))
        {
            return new SessionTextPart(Fenced(heading, mimeType, decoded));
        }

        return new SessionTextPart("[Attached resource not shown: " + OneLine(heading) + " " + OneLine(mimeType ?? "unknown type")
            + ", " + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " bytes, binary content is not passed to the model]");
    }

    /// <summary>
    /// A local image link is attached when the engine accepts it; when it
    /// does not (outside what <c>/attach</c> resolves, too large, not a valid
    /// image, or no image input), the link becomes the file mention.
    /// </summary>
    private static async Task<SessionContentPart> LinkAsync(JsonElement block, Func<string, Task<PromptAttachmentResult>> attachFile,
        List<string> warnings,
        Func<ResourceKind, string, Task<PromptAttachmentResult>>? attachResourceFile,
        Func<SessionAttachmentPart, Task<bool>>? claimDraft)
    {
        var uri = JsonParams.RequiredString(block, "uri");
        if (claimDraft is not null && CrystalWire.DraftReference(uri) is { } reference)
        {
            return await claimDraft(reference)
                ? reference
                : throw JsonRpcException.InvalidParams("The prompt contains an unavailable draft attachment.");
        }

        if (TryLocalPath(uri, out var path) && File.Exists(path))
        {
            var mimeType = JsonParams.OptionalString(block, "mimeType");
            if ((ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                    || mimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
                && (await attachFile(path)).Attachment is { } image)
            {
                return image;
            }

            if (attachResourceFile is not null && ResourceKinds.TryIdentifyAttachment(mimeType, path, out var kind))
            {
                var result = await attachResourceFile(kind, path);
                if (result.Attachment is { } attachment)
                {
                    return attachment;
                }

                warnings.Add(ResourceKinds.Title(kind) + " not attached: " + OneLine(result.Error));
            }
        }

        return new SessionTextPart(Link(block, uri));
    }

    private static string Link(JsonElement block, string uri)
    {
        var name = JsonParams.OptionalString(block, "title") ?? JsonParams.RequiredString(block, "name");
        var size = block.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var bytes)
            ? ", " + bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes"
            : string.Empty;
        if (TryLocalPath(uri, out var path))
        {
            var kind = Directory.Exists(path) ? "Linked directory" : "Linked file";
            var missing = File.Exists(path) || Directory.Exists(path) ? string.Empty : " (not found)";
            return "[" + kind + ": " + OneLine(name) + " at " + OneLine(path) + size + missing + "]";
        }

        var mimeType = JsonParams.OptionalString(block, "mimeType");
        var type = mimeType is null ? string.Empty : " (" + OneLine(mimeType) + ")";
        return "[Linked resource: " + OneLine(name) + " " + OneLine(uri) + type + size
            + " - Crystal Code did not open this link]";
    }

    private static string Heading(string uri) => TryLocalPath(uri, out var path) ? path : uri;

    private static string Fenced(string heading, string? mimeType, string text)
    {
        if (text.Length > MaximumResourceCharacters)
        {
            text = text[..MaximumResourceCharacters] + "\n[Resource truncated]";
        }

        var fence = "```";
        while (text.Contains(fence, StringComparison.Ordinal))
        {
            fence += "`";
        }

        var type = mimeType is null ? string.Empty : " (" + OneLine(mimeType) + ")";
        return "Attached resource: " + OneLine(heading) + type + "\n" + fence + "\n"
            + Untrusted(text.Replace("\r\n", "\n", StringComparison.Ordinal)) + "\n" + fence;
    }

    private static string Untrusted(string text) =>
        text.Replace(AttachmentMarkerText.Prefix.ToString(), string.Empty, StringComparison.Ordinal);

    /// <summary>A <c>file://</c> URI with no remote host and an absolute local path.</summary>
    private static bool TryLocalPath(string uri, out string path)
    {
        path = string.Empty;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeFile
            || !(parsed.IsLoopback || string.IsNullOrEmpty(parsed.Host)))
        {
            return false;
        }

        var local = parsed.LocalPath;
        path = Path.GetFullPath(local);
        return true;
    }

    private static bool IsTextMime(string? mimeType) =>
        mimeType is not null
        && (mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || mimeType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            || mimeType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase)
            || mimeType is "application/json" or "application/xml" or "application/javascript"
                or "application/x-yaml" or "application/yaml" or "application/toml");

    private static bool TryUtf8(byte[] bytes, out string text)
    {
        try
        {
            text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return true;
        }
        catch (System.Text.DecoderFallbackException)
        {
            text = string.Empty;
            return false;
        }
    }

    /// <summary>One line, no control characters, bounded length.</summary>
    internal static string OneLine(string value)
    {
        var builder = new System.Text.StringBuilder(Math.Min(value.Length, MaximumValueCharacters));
        foreach (var character in value)
        {
            if (builder.Length >= MaximumValueCharacters)
            {
                builder.Append("...");
                break;
            }

            if (char.IsControl(character))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }

                continue;
            }

            if (character == AttachmentMarkerText.Prefix)
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString().Trim();
    }
}
