using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Gateway.Core.Errors;

namespace Gateway.Identity.Exchange;

/// <summary>
/// What to exchange for.
/// </summary>
/// <param name="SubjectToken">Validated subject (human) token.</param>
/// <param name="ActorToken">Validated actor (agent) token.</param>
/// <param name="Audience">Target server's registered audience.</param>
/// <param name="Scope">Minimum scope for the tool, if any.</param>
public sealed record TokenExchangeRequest(string SubjectToken, string ActorToken, string Audience, string? Scope);

/// <summary>
/// An audience-bound token issued by the subject's IdP.
/// </summary>
/// <param name="AccessToken">The token (never logged, never stored outside process memory).</param>
/// <param name="ExpiresAt">Expiry.</param>
public sealed record ExchangedToken(string AccessToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Obtains audience-bound tokens from one subject IdP.
/// </summary>
public interface ITokenExchangeClient
{
    /// <summary>Subject identity provider served.</summary>
    string SubjectProviderId { get; }

    /// <summary>
    /// Performs one exchange.
    /// </summary>
    /// <param name="request">Request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The exchanged token.</returns>
    /// <exception cref="GatewayRejection">503 <c>credential_exchange_failed</c> on any failure.</exception>
    Task<ExchangedToken> ExchangeAsync(TokenExchangeRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Shared OAuth token-endpoint mechanics: client authentication, bounded response parsing and fail-closed error mapping.
/// Error responses are never echoed (they can contain token fragments).
/// </summary>
/// <param name="options">Client options.</param>
/// <param name="http">HTTP client for the token endpoint.</param>
/// <param name="clock">Time source.</param>
public abstract class OAuthTokenExchangeClient(TokenExchangeClientOptions options, HttpClient http, TimeProvider clock) : ITokenExchangeClient
{
    /// <summary>Largest token response accepted.</summary>
    private const int MaxResponseBytes = 64 * 1024;

    /// <inheritdoc />
    public string SubjectProviderId => options.SubjectProviderId;

    /// <summary>Client options.</summary>
    protected TokenExchangeClientOptions Options => options;

    /// <inheritdoc />
    public async Task<ExchangedToken> ExchangeAsync(TokenExchangeRequest request, CancellationToken cancellationToken)
    {
        var form = GrantParameters(request).Concat(ClientAuthentication()).ToList();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);
        try
        {
            using var response = await http.PostAsync(options.TokenEndpoint, new FormUrlEncodedContent(form), timeout.Token);
            if (!response.IsSuccessStatusCode) throw Failed($"the identity provider refused the exchange (HTTP {(int)response.StatusCode})");
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw Failed("the response is too large");

            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(timeout.Token);
            if (string.IsNullOrEmpty(body?.AccessToken) || body.ExpiresIn <= 0) throw Failed("the response has no access token or lifetime");
            return new ExchangedToken(body.AccessToken, clock.GetUtcNow().AddSeconds(body.ExpiresIn));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or NotSupportedException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw Failed("the identity provider is unreachable or returned an invalid response");
        }
    }

    /// <summary>
    /// Returns the grant-specific form parameters.
    /// </summary>
    /// <param name="request">Exchange request.</param>
    /// <returns>Form parameters.</returns>
    protected abstract IEnumerable<KeyValuePair<string, string>> GrantParameters(TokenExchangeRequest request);

    /// <summary>
    /// Client authentication parameters: a federated assertion read fresh from file, or a client secret.
    /// </summary>
    private IEnumerable<KeyValuePair<string, string>> ClientAuthentication()
    {
        yield return new("client_id", options.ClientId);
        if (options.ClientAssertionFile is { Length: > 0 } file)
        {
            yield return new("client_assertion_type", "urn:ietf:params:oauth:client-assertion-type:jwt-bearer");
            yield return new("client_assertion", File.ReadAllText(file).Trim());
        }
        else
        {
            yield return new("client_secret", options.ClientSecret!);
        }
    }

    /// <summary>
    /// The structured fail-closed rejection.
    /// </summary>
    private GatewayRejection Failed(string problem) =>
        GatewayRejection.Unavailable(GatewayReasons.CredentialExchangeFailed, $"Credential exchange with '{options.SubjectProviderId}' failed: {problem}.");

    /// <summary>
    /// The parts of an OAuth token response the gateway uses.
    /// </summary>
    private sealed class TokenResponse
    {
        /// <summary>Issued token.</summary>
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        /// <summary>Lifetime in seconds.</summary>
        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}

/// <summary>
/// RFC 8693 token exchange (Keycloak standard token exchange and compliant IdPs): the subject token is exchanged for an
/// access token whose audience is the target server only.
/// </summary>
/// <param name="options">Client options.</param>
/// <param name="http">HTTP client.</param>
/// <param name="clock">Time source.</param>
public sealed class Rfc8693TokenExchangeClient(TokenExchangeClientOptions options, HttpClient http, TimeProvider clock)
    : OAuthTokenExchangeClient(options, http, clock)
{
    private const string AccessTokenType = "urn:ietf:params:oauth:token-type:access_token";

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string>> GrantParameters(TokenExchangeRequest request)
    {
        yield return new("grant_type", "urn:ietf:params:oauth:grant-type:token-exchange");
        yield return new("subject_token", request.SubjectToken);
        yield return new("subject_token_type", AccessTokenType);
        yield return new("requested_token_type", AccessTokenType);
        yield return new("audience", request.Audience);
        if (request.Scope is { Length: > 0 } scope) yield return new("scope", scope);
        if (Options.SendActorToken)
        {
            yield return new("actor_token", request.ActorToken);
            yield return new("actor_token_type", AccessTokenType);
        }
    }
}

/// <summary>
/// Microsoft Entra on-behalf-of: the subject token is the assertion; the scope names the target server's application
/// (<c>{audience}/{scope}</c>, or <c>{audience}/.default</c>).
/// </summary>
/// <param name="options">Client options.</param>
/// <param name="http">HTTP client.</param>
/// <param name="clock">Time source.</param>
public sealed class EntraOnBehalfOfClient(TokenExchangeClientOptions options, HttpClient http, TimeProvider clock)
    : OAuthTokenExchangeClient(options, http, clock)
{
    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string>> GrantParameters(TokenExchangeRequest request)
    {
        yield return new("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer");
        yield return new("assertion", request.SubjectToken);
        yield return new("requested_token_use", "on_behalf_of");
        yield return new("scope", $"{request.Audience.TrimEnd('/')}/{(string.IsNullOrEmpty(request.Scope) ? ".default" : request.Scope)}");
    }
}
