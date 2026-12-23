using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.Policy.Client.Auth;
using Platform.Policy.Client.Caching;

namespace LlmGateway.Pipeline.Routing;

/// <summary>
/// Supplies the models an agent identity may route to (LG-09, contract-authorization).
/// </summary>
public interface IModelAllowlistSource
{
    /// <summary>
    /// Fetches the allowlist.
    /// </summary>
    /// <param name="principalId">Agent identity principal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The allowlist (empty when the agent may route nowhere).</returns>
    /// <exception cref="PolicyUnavailableException">When the source cannot be reached.</exception>
    Task<ModelAllowlist> FetchAsync(string principalId, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the allowlist from the registry's gateway API (<c>GET /v1/gateway/models/allowlist/{principalId}</c>) with the
/// resilient registry client.
/// </summary>
/// <param name="httpClients">HTTP client factory.</param>
/// <param name="tokens">Registry token source.</param>
public sealed class RegistryModelAllowlistSource(IHttpClientFactory httpClients, IRegistryTokenSource tokens) : IModelAllowlistSource
{
    /// <inheritdoc />
    public async Task<ModelAllowlist> FetchAsync(string principalId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/gateway/models/allowlist/{Uri.EscapeDataString(principalId)}");
            if (await tokens.GetTokenAsync(cancellationToken) is { } token) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClients.CreateClient(RegistryPolicyClient.ClientName).SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<ModelAllowlist>(RegistryPolicyClient.Json, cancellationToken)
                   ?? throw new PolicyUnavailableException("The registry returned an empty allowlist.");
        }
        catch (Exception ex) when (ex is not PolicyUnavailableException && !cancellationToken.IsCancellationRequested)
        {
            throw new PolicyUnavailableException("The registry could not be reached for the model allowlist.", ex);
        }
    }
}

/// <summary>
/// Caches allowlists for the policy cache's timings (ADR-0017 decision 5): fresh for
/// <see cref="PolicyCacheOptions.RevalidateAfter"/>; during a registry outage a cached copy is served until
/// <see cref="PolicyCacheOptions.HardTtl"/>, after which the call fails closed.
/// </summary>
public sealed class CachedModelAllowlist
{
    private readonly IModelAllowlistSource _source;
    private readonly PolicyCacheOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<CachedModelAllowlist> _logger;
    private readonly ConcurrentDictionary<string, (ModelAllowlist List, DateTimeOffset FetchedAt)> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the cache.
    /// </summary>
    /// <param name="source">Underlying source.</param>
    /// <param name="options">Cache timings.</param>
    /// <param name="clock">Clock.</param>
    /// <param name="logger">Logger.</param>
    public CachedModelAllowlist(IModelAllowlistSource source, IOptions<PolicyCacheOptions> options, TimeProvider clock, ILogger<CachedModelAllowlist> logger)
    {
        _source = source;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Returns the allowlist for a principal.
    /// </summary>
    /// <param name="principalId">Agent identity principal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The allowlist.</returns>
    /// <exception cref="PolicyUnavailableException">When it cannot be fetched and no cached copy is valid.</exception>
    public async Task<ModelAllowlist> GetAsync(string principalId, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var cached = _entries.TryGetValue(principalId, out var entry) ? entry : default((ModelAllowlist, DateTimeOffset)?);
        if (cached is { } fresh && now - fresh.Item2 < _options.RevalidateAfter) return fresh.Item1;

        try
        {
            var list = await _source.FetchAsync(principalId, cancellationToken);
            _entries[principalId] = (list, now);
            return list;
        }
        catch (PolicyUnavailableException) when (cached is { } stale && now - stale.Item2 < _options.HardTtl)
        {
            _logger.LogWarning("Registry unavailable; serving the cached model allowlist for {Principal} fetched at {FetchedAt}.", principalId, stale.Item2);
            return stale.Item1;
        }
    }

    /// <summary>
    /// Drops every cached allowlist (contract, catalog or agent changes).
    /// </summary>
    public void Clear() => _entries.Clear();
}
