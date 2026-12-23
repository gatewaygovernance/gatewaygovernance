using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace Platform.Policy.Client.Auth;

/// <summary>
/// Managed identity / workload identity token source (production default: no secrets to manage).
/// </summary>
/// <param name="options">Registry client options (scope).</param>
public sealed class ManagedIdentityTokenSource(IOptions<RegistryClientOptions> options) : IRegistryTokenSource
{
    private readonly TokenCredential _credential = new DefaultAzureCredential();

    /// <inheritdoc />
    public async Task<string?> GetTokenAsync(CancellationToken cancellationToken) =>
        (await _credential.GetTokenAsync(new TokenRequestContext([options.Value.Scope]), cancellationToken)).Token;
}

/// <summary>
/// OAuth 2.0 client-credentials token source with in-memory caching until shortly before expiry.
/// </summary>
/// <param name="http">HTTP client for the token endpoint.</param>
/// <param name="options">Registry client options.</param>
/// <param name="clock">Time source.</param>
public sealed class ClientCredentialsTokenSource(HttpClient http, IOptions<RegistryClientOptions> options, TimeProvider clock) : IRegistryTokenSource
{
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Token, DateTimeOffset ExpiresAt)? _cached;

    /// <inheritdoc />
    public async Task<string?> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (_cached is { } cached && cached.ExpiresAt - RefreshMargin > clock.GetUtcNow()) return cached.Token;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_cached is { } fresh && fresh.ExpiresAt - RefreshMargin > clock.GetUtcNow()) return fresh.Token;

            var settings = options.Value;
            using var response = await http.PostAsync(settings.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId ?? string.Empty,
                ["client_secret"] = settings.ClientSecret ?? string.Empty,
                ["scope"] = settings.Scope,
            }), cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken)
                       ?? throw new InvalidOperationException("Empty token response.");
            _cached = (body.AccessToken, clock.GetUtcNow().AddSeconds(body.ExpiresIn));
            return body.AccessToken;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Token endpoint response.
    /// </summary>
    /// <param name="AccessToken">Access token.</param>
    /// <param name="ExpiresIn">Lifetime in seconds.</param>
    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

/// <summary>
/// No authentication (only for tests against an in-process fake registry).
/// </summary>
public sealed class NoTokenSource : IRegistryTokenSource
{
    /// <inheritdoc />
    public Task<string?> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}
