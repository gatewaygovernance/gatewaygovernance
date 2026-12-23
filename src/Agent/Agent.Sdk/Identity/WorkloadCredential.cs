using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.Identity;

/// <summary>
/// Supplies the agent's own token for a gateway (AR-F04 token acquisition). The agent authenticates only with its
/// platform identity (AR-01): there is no setting for a key, a client secret or a password.
/// </summary>
public interface IAgentCredential
{
    /// <summary>
    /// Returns a current token for a scope.
    /// </summary>
    /// <param name="scope">Scope (one gateway).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The access token.</returns>
    /// <exception cref="AgentIdentityUnavailableException">When no token can be obtained.</exception>
    ValueTask<string> GetTokenAsync(string scope, CancellationToken cancellationToken);
}

/// <summary>
/// Raised when the agent cannot obtain its own token; the turn fails as an upstream error.
/// </summary>
/// <param name="message">Message (never contains a token).</param>
/// <param name="inner">Underlying failure.</param>
public sealed class AgentIdentityUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Workload identity federation, bound from <c>AgentIdentity</c>: the platform projects a signed workload token into the
/// pod (<see cref="FederatedTokenFile"/>), and the identity provider exchanges it for an access token with the
/// client-credentials grant and a JWT client assertion (RFC 7523). Works with any provider that federates workload
/// tokens (Entra workload identity, Keycloak, others).
/// </summary>
public sealed class WorkloadIdentityOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "AgentIdentity";

    /// <summary>The identity provider's token endpoint (HTTPS).</summary>
    public Uri? TokenEndpoint { get; set; }

    /// <summary>The agent's client id at the identity provider.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Path of the projected workload token the platform rotates.</summary>
    public string FederatedTokenFile { get; set; } = "/var/run/secrets/tokens/workload-token";

    /// <summary>
    /// Checks the settings.
    /// </summary>
    /// <param name="isDevelopment">Whether plain HTTP is tolerated.</param>
    /// <exception cref="InvalidOperationException">When a setting is missing or the endpoint is not HTTPS.</exception>
    public void Validate(bool isDevelopment)
    {
        if (TokenEndpoint is null || !TokenEndpoint.IsAbsoluteUri) throw new InvalidOperationException($"{SectionName}:TokenEndpoint must be an absolute URL.");
        if (TokenEndpoint.Scheme != Uri.UriSchemeHttps && !isDevelopment) throw new InvalidOperationException($"{SectionName}:TokenEndpoint must use HTTPS.");
        if (string.IsNullOrWhiteSpace(ClientId)) throw new InvalidOperationException($"{SectionName}:ClientId is required.");
        if (string.IsNullOrWhiteSpace(FederatedTokenFile)) throw new InvalidOperationException($"{SectionName}:FederatedTokenFile is required.");
    }
}

/// <summary>
/// <see cref="IAgentCredential"/> over workload identity federation, with tokens cached in memory only until two minutes
/// before they expire. The projected token is re-read on each exchange, so its rotation needs no restart.
/// </summary>
/// <param name="options">Federation settings.</param>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="clock">Time source.</param>
public sealed class FederatedWorkloadCredential(IOptions<WorkloadIdentityOptions> options, IHttpClientFactory httpClients, TimeProvider clock) : IAgentCredential
{
    /// <summary>Named HTTP client for the token endpoint.</summary>
    public const string ClientName = "agent-identity";

    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expiry)> _tokens = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public async ValueTask<string> GetTokenAsync(string scope, CancellationToken cancellationToken)
    {
        if (_tokens.TryGetValue(scope, out var cached) && cached.Expiry - RefreshMargin > clock.GetUtcNow()) return cached.Token;

        var settings = options.Value;
        try
        {
            var assertion = (await File.ReadAllTextAsync(settings.FederatedTokenFile, cancellationToken)).Trim();
            using var response = await httpClients.CreateClient(ClientName).PostAsync(settings.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = settings.ClientId,
                ["scope"] = scope,
                ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
                ["client_assertion"] = assertion,
            }), cancellationToken);
            if (!response.IsSuccessStatusCode) throw new AgentIdentityUnavailableException($"The identity provider refused the agent's token request ({(int)response.StatusCode}).");

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var token = body.RootElement.GetProperty("access_token").GetString() ?? throw new AgentIdentityUnavailableException("The identity provider returned no token.");
            var lifetime = body.RootElement.TryGetProperty("expires_in", out var expiresIn) ? TimeSpan.FromSeconds(expiresIn.GetInt32()) : TimeSpan.FromMinutes(5);
            _tokens[scope] = (token, clock.GetUtcNow() + lifetime);
            return token;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException or KeyNotFoundException or UnauthorizedAccessException)
        {
            throw new AgentIdentityUnavailableException("The agent's workload token could not be exchanged.", ex);
        }
    }
}
