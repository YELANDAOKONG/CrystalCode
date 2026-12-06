using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

/// <summary>Uploads one already-authorized stream to the official Gemini Developer API.</summary>
internal sealed class GeminiFilesClient(
    HttpClient http,
    string apiKey,
    TimeSpan timeout,
    TimeProvider? clock = null,
    TimeSpan? pollInterval = null)
{
    private const string Host = "generativelanguage.googleapis.com";
    private const string UploadPath = "/upload/v1beta/files";
    private const string ApiKeyHeader = "x-goog-api-key";
    private const string UploadCommandHeader = "X-Goog-Upload-Command";
    private const string UploadUrlHeader = "X-Goog-Upload-URL";
    private const string FilePrefix = "files/";
    private const int MaximumFileIdLength = 40;
    private const int MaximumMetadataBytes = 64 * 1024;
    private static readonly Uri UploadEndpoint = new($"https://{Host}{UploadPath}");
    private static readonly Uri FilesEndpoint = new($"https://{Host}/v1beta/");

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly TimeSpan _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);

    public async Task<GeminiUploadedFile> UploadAsync(
        Stream source, long length, string mimeType, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        var token = linked.Token;
        try
        {
            var uploadUri = await StartAsync(length, mimeType, token);
            using var finalize = new HttpRequestMessage(HttpMethod.Post, uploadUri)
            {
                Content = new StreamContent(source)
            };
            finalize.Content.Headers.ContentLength = length;
            finalize.Content.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            finalize.Headers.Add("X-Goog-Upload-Offset", "0");
            finalize.Headers.Add(UploadCommandHeader, "upload, finalize");
            // The capability URL authorizes this request. Do not attach the API key.
            using var response = await SendAsync(finalize, token);
            using var upload = await ReadJsonAsync(response, token);
            if (upload.RootElement.ValueKind != JsonValueKind.Object
                || !upload.RootElement.TryGetProperty("file", out var file))
            {
                throw InvalidMetadata();
            }

            var name = ReadName(file);
            var ready = ReadReadyFile(file, name);
            while (ready is null)
            {
                await Task.Delay(_pollInterval, _clock, token);
                using var poll = FileRequest(name);
                using var status = await SendAsync(poll, token);
                using var metadata = await ReadJsonAsync(status, token);
                ready = ReadReadyFile(metadata.RootElement, name);
            }

            token.ThrowIfCancellationRequested();
            return ready;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Gemini file upload or processing timed out.");
        }
    }

    public async Task<bool> IsMissingAsync(string name, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        using var request = FileRequest(name);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
        return response.StatusCode == HttpStatusCode.NotFound;
    }

    private async Task<Uri> StartAsync(long length, string mimeType, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, UploadEndpoint)
        {
            // A local path or file name is unnecessary for an uploaded media reference.
            Content = JsonContent.Create(new { file = new { } })
        };
        request.Headers.Add(ApiKeyHeader, apiKey);
        request.Headers.Add("X-Goog-Upload-Protocol", "resumable");
        request.Headers.Add(UploadCommandHeader, "start");
        request.Headers.Add("X-Goog-Upload-Header-Content-Length", length.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-Goog-Upload-Header-Content-Type", mimeType);
        using var response = await SendAsync(request, cancellationToken);
        var locations = response.Headers.TryGetValues(UploadUrlHeader, out var values) ? values.ToArray() : [];
        if (locations.Length != 1
            || !Uri.TryCreate(locations[0], UriKind.Absolute, out var uri)
            || !IsOfficialUri(uri)
            || uri.AbsolutePath != UploadPath)
        {
            throw new GeminiException("Gemini returned an invalid file upload URL.");
        }

        return uri;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = (int)response.StatusCode;
        response.Dispose();
        throw new GeminiException(FormattableString.Invariant($"Gemini Files API request failed (HTTP {status})."), status);
    }

    private HttpRequestMessage FileRequest(string name)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(FilesEndpoint, name));
        request.Headers.Add(ApiKeyHeader, apiKey);
        return request;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(MaximumMetadataBytes, cancellationToken);
            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or HttpRequestException)
        {
            throw InvalidMetadata();
        }
    }

    private static GeminiUploadedFile? ReadReadyFile(JsonElement file, string name)
    {
        if (ReadName(file) != name)
        {
            throw InvalidMetadata();
        }

        switch (GetString(file, "state"))
        {
            case null:
            case "STATE_UNSPECIFIED":
            case "PROCESSING":
                return null;
            case "FAILED":
                throw new GeminiException("Gemini could not process the uploaded file.");
            case "ACTIVE":
                break;
            default:
                throw InvalidMetadata();
        }

        if (!Uri.TryCreate(GetString(file, "uri"), UriKind.Absolute, out var uri)
            || !IsOfficialUri(uri)
            || uri.Query.Length != 0
            || (uri.AbsolutePath != $"/v1beta/{name}" && uri.AbsolutePath != $"/v1/{name}"))
        {
            throw InvalidMetadata();
        }

        DateTimeOffset? expiresAt = null;
        if (file.TryGetProperty("expirationTime", out var expiration))
        {
            if (expiration.ValueKind != JsonValueKind.String || !expiration.TryGetDateTimeOffset(out var parsed))
            {
                throw InvalidMetadata();
            }

            expiresAt = parsed;
        }

        return new GeminiUploadedFile(name, uri, expiresAt);
    }

    private static string ReadName(JsonElement file)
    {
        if (file.ValueKind != JsonValueKind.Object || GetString(file, "name") is not { } name
            || !name.StartsWith(FilePrefix, StringComparison.Ordinal))
        {
            throw InvalidMetadata();
        }

        var id = name.AsSpan(FilePrefix.Length);
        if (id.Length is < 1 or > MaximumFileIdLength || id[0] == '-' || id[^1] == '-')
        {
            throw InvalidMetadata();
        }

        foreach (var character in id)
        {
            if (character is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            {
                throw InvalidMetadata();
            }
        }

        return name;
    }

    private static string? GetString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool IsOfficialUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == Host && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    private static GeminiException InvalidMetadata() => new("Gemini returned invalid file metadata.");
}
