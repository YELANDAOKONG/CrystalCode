using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Authentication.Interfaces;
using CrystalCode.Engine.Configuration;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Authentication.ChatGpt;

/// <summary>
/// Attaches the saved access token to each request, renews it shortly before
/// it expires, and after a 401 renews it once and sends the request again.
/// Renewal runs under the vault's cross-process lock because the refresh
/// token rotates.
/// </summary>
internal sealed class ChatGptAuthHandler : DelegatingHandler
{
    private const string TurnHeader = "x-codex-turn-state";
    private readonly ConditionalWeakTable<object, ChatGptTurnState> _turns = new();
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    private readonly ProviderName _provider;
    private readonly IAuthenticationVault _vault;
    private readonly ChatGptTokenClient _tokens;
    private readonly TimeProvider _clock;
    private ChatGptCredentialRecord? _cached;

    public ChatGptAuthHandler(
        ProviderName provider,
        IAuthenticationVault vault,
        ChatGptTokenClient tokens,
        TimeProvider clock)
    {
        _provider = provider;
        _vault = vault;
        _tokens = tokens;
        _clock = clock;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        request.Options.Set(ProviderHttpRequestOptions.InferenceAttempts, 0);
        // Buffered so a second attempt can send the same body.
        if (request.Content is not null)
        {
            await request.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
        }

        var login = await GetLoginAsync(rejected: null, cancellationToken).ConfigureAwait(false);
        var state = request.Options.TryGetValue(ProviderHttpRequestOptions.TurnIdentity, out var turn)
            && request.RequestUri?.AbsoluteUri == "https://api.openai.com/v1/responses"
            && !request.Headers.Contains(TurnHeader)
            ? _turns.GetValue(turn, static _ => new ChatGptTurnState())
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        request.Options.Set(ProviderHttpRequestOptions.InferenceAttempts, 1);
        var response = await SendAttemptAsync(request, login, state, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        response.Dispose();
        var renewed = await GetLoginAsync(rejected: login.AccessToken, cancellationToken).ConfigureAwait(false);
        using var retry = await CloneAsync(request, cancellationToken).ConfigureAwait(false);

        if (request.Options.TryGetValue(ProviderHttpRequestOptions.AdditionalAttempt, out var prepareRetry))
        {
            prepareRetry(retry);
        }

        cancellationToken.ThrowIfCancellationRequested();
        request.Options.Set(ProviderHttpRequestOptions.InferenceAttempts, 2);
        return await SendAttemptAsync(retry, renewed, state, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAttemptAsync(
        HttpRequestMessage request, ChatGptCredentialRecord login, ChatGptTurnState? state,
        CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var route = state?.Read(login.Subject);
        if (route is not null)
        {
            request.Headers.Add(TurnHeader, route);
        }

        try
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (state is not null && response.IsSuccessStatusCode
                && response.Headers.TryGetValues(TurnHeader, out var values)
                && values.ToArray() is [var value] && value.Length > 0
                && value.All(c => c is >= '!' and <= '~'))
            {
                state.Remember(login.Subject, value);
            }

            return response;
        }
        finally
        {
            // A 401 retry must choose its route after resolving the new login.
            if (route is not null)
            {
                request.Headers.Remove(TurnHeader);
            }
        }
    }

    private async Task<ChatGptCredentialRecord> GetLoginAsync(string? rejected, CancellationToken cancellationToken)
    {
        if (rejected is null
            && _cached is { } cached
            && cached.IsFresh(_clock.GetUtcNow(), Skew))
        {
            return cached;
        }

        var record = await _vault.RunExclusiveAsync(
            token => RenewAsync(rejected, token),
            cancellationToken).ConfigureAwait(false);
        _cached = record;
        return record;
    }

    private async Task<ChatGptCredentialRecord> RenewAsync(string? rejected, CancellationToken cancellationToken)
    {
        var json = await _vault.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            throw NotSignedIn();
        }

        var current = ChatGptCredentialRecord.Parse(json);
        // Another process may have renewed while this one waited for the lock.
        var stillUsable = rejected is null
            ? current.IsFresh(_clock.GetUtcNow(), Skew)
            : !string.Equals(current.AccessToken, rejected, StringComparison.Ordinal)
                && current.IsFresh(_clock.GetUtcNow(), Skew);
        if (stillUsable)
        {
            return current;
        }

        ChatGptTokenResponse response;
        try
        {
            response = await _tokens.RefreshAsync(current.ClientId, current.RefreshToken, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TokenEndpointException exception) when (exception.IsInvalidGrant)
        {
            throw new AuthenticationFailedException(
                $"The saved login for {_provider.Value} was rejected. Run crystal login {_provider.Value}.");
        }
        catch (TokenEndpointException exception)
        {
            throw new AuthenticationFailedException(
                $"Renewing the login for {_provider.Value} failed. {exception.Message}");
        }

        var now = _clock.GetUtcNow();
        var next = current with
        {
            AccessToken = response.AccessToken,
            RefreshToken = response.RefreshToken,
            IdToken = response.IdToken ?? current.IdToken,
            Scopes = response.Scopes.Count > 0 ? response.Scopes : current.Scopes,
            ExpiresAt = now.AddSeconds(response.ExpiresInSeconds),
            SavedAt = now
        };
        await _vault.WriteAsync(next.ToJson(), cancellationToken).ConfigureAwait(false);
        return next;
    }

    private AuthenticationFailedException NotSignedIn() =>
        new($"Provider {_provider.Value} is not signed in. Run crystal login {_provider.Value}.");

    private static async Task<HttpRequestMessage> CloneAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            clone.Content = new ByteArrayContent(bytes);
            foreach (var header in request.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return clone;
    }
}
