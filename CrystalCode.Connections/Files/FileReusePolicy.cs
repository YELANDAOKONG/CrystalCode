using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;

namespace CrystalCode.Connections.Files;

/// <summary>Partitions uploaded references without storing credentials or header values.</summary>
internal sealed class FileReusePolicy
{
    private readonly string _adapter;
    private readonly string _endpoint;
    private readonly string _authorization;

    private FileReusePolicy(ProviderDefinition provider, string key, IReadOnlyDictionary<string, string> headers)
    {
        _adapter = provider.Protocol.Value;
        _endpoint = provider.BaseUri.AbsoluteUri.TrimEnd('/');
        LifetimeHours = provider.Protocol == ProviderProtocol.Gemini ? 48 : provider.FileExpiryHours ?? 24;
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Provider = provider.Name.Value,
            provider.Organization,
            provider.Project,
            Headers = headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => new[] { pair.Key.ToLowerInvariant(), pair.Value })
        });
        _authorization = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), identity));
    }

    public int LifetimeHours { get; }

    public static FileReusePolicy? Create(ProviderDefinition provider, string key, IReadOnlyDictionary<string, string> headers) =>
        provider.FilesApi && provider.FileReuse && !string.IsNullOrWhiteSpace(key)
            ? new FileReusePolicy(provider, key, headers)
            : null;

    public FileReferenceScope Scope(string mime)
    {
        var profile = Encoding.UTF8.GetBytes(FormattableString.Invariant($"v1:{LifetimeHours}:{mime}"));
        return new FileReferenceScope(_adapter, _endpoint, _authorization, SHA256.HashData(profile).ToImmutableArray());
    }

    public FileUploadResult<T> Ready<T>(T file, string handle, DateTimeOffset? expiresAt, Action onPublished)
        where T : class
    {
        var now = DateTimeOffset.UtcNow;
        if (expiresAt is not { } expiry || expiry <= now.AddMinutes(5))
        {
            return new FileUploadResult<T>(file, RemoteExpiresUtc: expiresAt);
        }

        var limit = now.AddHours(LifetimeHours);
        var until = (expiry < limit ? expiry : limit).AddMinutes(-5);
        return new FileUploadResult<T>(file, Encoding.UTF8.GetBytes(handle).ToImmutableArray(), until, expiry)
        {
            OnPublished = onPublished
        };
    }
}
