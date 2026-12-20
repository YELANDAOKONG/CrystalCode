using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Connections.Files;

/// <summary>Owns multipart Files API operations on an official API-key endpoint.</summary>
internal sealed class MultipartFilesClient(
    HttpClient http, ProviderProtocol protocol, string apiKey, TimeSpan timeout,
    IReadOnlyDictionary<string, string> chatHeaders, FileReusePolicy? reuse = null) : IDisposable
{
    private const int MetadataBytes = 64 * 1024;
    private readonly string _lifetimeSeconds = ((reuse?.LifetimeHours ?? 1) * 3600).ToString(CultureInfo.InvariantCulture);
    private const long MaximumExpirationSeconds = 253402300799;
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(30);
    private readonly bool _anthropic = protocol == ProviderProtocol.Anthropic;

    public FileReusePolicy? Reuse { get; } = reuse;

    internal static HttpClient CreateTransport() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<UploadedFile> UploadAsync(Stream stream, long length, string mimeType,
        Action<string> track, CancellationToken cancellationToken)
    {
        if (mimeType is not ("application/pdf" or "text/plain"))
        {
            throw new NotSupportedException("The Files API client accepts PDF and plain-text documents.");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var request = CreateRequest(HttpMethod.Post);
            using var form = new MultipartFormDataContent();
            using var file = new StreamContent(stream);
            file.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            file.Headers.ContentLength = length;
            form.Add(file, "file", mimeType == "application/pdf" ? "document.pdf" : "document.txt");
            if (_anthropic)
            {
                form.Add(new StringContent(_lifetimeSeconds), "expires_in_seconds");
            }
            else
            {
                form.Add(new StringContent("user_data"), "purpose");
                form.Add(new StringContent("created_at"), "expires_after[anchor]");
                form.Add(new StringContent(_lifetimeSeconds), "expires_after[seconds]");
            }

            request.Content = form;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new FilesApiException(FormattableString.Invariant($"The provider file upload failed (HTTP {status})."), status);
            }

            using var metadata = await ReadMetadataAsync(response, deadline.Token);
            var data = metadata.RootElement;
            if (data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("id", out var value) || value.ValueKind != JsonValueKind.String
                || value.GetString() is not { } id || !IsFileId(id))
            {
                throw InvalidMetadata();
            }

            track(id);
            if (data.TryGetProperty("status", out var statusValue) && statusValue.ValueKind == JsonValueKind.String
                && statusValue.GetString() is "error" or "failed")
            {
                throw new FilesApiException("The provider could not process the uploaded document.");
            }

            return new UploadedFile(id, ReadExpiration(data));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The file upload timed out.");
        }
    }

    public async Task<bool> IsMissingOrExpiredAsync(string id, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CleanupTimeout);
        try
        {
            using var request = CreateRequest(HttpMethod.Get, id);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return true;
            }

            if (!_anthropic || !response.IsSuccessStatusCode)
            {
                return false;
            }

            // Anthropic keeps metadata accessible after the file content expires.
            using var metadata = await ReadMetadataAsync(response, deadline.Token).ConfigureAwait(false);
            var data = metadata.RootElement;
            return data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("id", out var fileId) && fileId.ValueKind == JsonValueKind.String
                && fileId.ValueEquals(id) && ReadExpiration(data) is { } expiration && expiration <= DateTimeOffset.UtcNow;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException or FilesApiException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    public async Task DeleteAsync(string id)
    {
        try
        {
            using var deadline = new CancellationTokenSource(CleanupTimeout);
            using var request = CreateRequest(HttpMethod.Delete, id);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (Exception)
        {
            // The remote expiration also covers process crashes and failed cleanup.
        }
    }

    public void Dispose() => http.Dispose();

    private HttpRequestMessage CreateRequest(HttpMethod method, string? id = null)
    {
        var endpoint = _anthropic ? "https://api.anthropic.com/v1/files" : "https://api.openai.com/v1/files";
        var request = new HttpRequestMessage(method, id is null ? endpoint : endpoint + "/" + Uri.EscapeDataString(id));
        if (_anthropic)
        {
            request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
            request.Headers.Add("anthropic-version", "2023-06-01");
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            foreach (var (name, value) in chatHeaders)
            {
                if (name.Equals("OpenAI-Organization", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("OpenAI-Project", StringComparison.OrdinalIgnoreCase))
                {
                    request.Headers.Add(name, value);
                }
            }
        }

        return request;
    }

    internal bool IsFileId(string id) =>
        id.Length is > 5 and <= 256
        && id.StartsWith(_anthropic ? "file_" : "file-", StringComparison.Ordinal)
        && id.AsSpan(5).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_") < 0;

    private DateTimeOffset? ReadExpiration(JsonElement data)
    {
        if (!data.TryGetProperty("expires_at", out var expiration) || expiration.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (_anthropic && expiration.ValueKind == JsonValueKind.String && expiration.TryGetDateTimeOffset(out var timestamp))
        {
            return timestamp;
        }

        if (!_anthropic && expiration.ValueKind == JsonValueKind.Number && expiration.TryGetInt64(out var seconds)
            && seconds is >= 0 and <= MaximumExpirationSeconds)
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        throw InvalidMetadata();
    }

    private static async Task<JsonDocument> ReadMetadataAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            await response.Content.LoadIntoBufferAsync(MetadataBytes, token);
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            return await JsonDocument.ParseAsync(stream, cancellationToken: token);
        }
        catch (Exception exception) when (exception is JsonException
            or HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded })
        {
            throw InvalidMetadata();
        }
    }

    private static FilesApiException InvalidMetadata() => new("The provider returned invalid file metadata.");
}
