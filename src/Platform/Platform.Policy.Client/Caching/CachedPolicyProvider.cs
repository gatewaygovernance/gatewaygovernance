using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Policy;

namespace Platform.Policy.Client.Caching;

/// <summary>
/// Two-tier policy cache in front of the registry (RG-N01, MG-N01): an in-process L1 for the hot path and a shared
/// L2 that survives pod restarts. Shared entries are revalidated with the registry after
/// <see cref="PolicyCacheOptions.RevalidateAfter"/>; during a registry outage they keep enforcement running until
/// <see cref="PolicyCacheOptions.HardTtl"/>, after which the gateway fails closed.
/// </summary>
public sealed class CachedPolicyProvider : IPolicyProvider
{
    private readonly IPolicySource _registry;
    private readonly IPolicyCacheStore _store;
    private readonly PolicyCacheOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<CachedPolicyProvider> _logger;
    private readonly PolicyCacheMetrics _metrics;
    private readonly ConcurrentDictionary<string, (CachedPolicy Entry, DateTimeOffset LocalExpiry)> _local = new();

    /// <summary>
    /// Creates the cache.
    /// </summary>
    /// <param name="registry">Underlying registry source.</param>
    /// <param name="store">Shared L2 store.</param>
    /// <param name="options">Cache timings.</param>
    /// <param name="clock">Time source.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="metrics">Lookup counter of the hosting gateway.</param>
    public CachedPolicyProvider(
        IPolicySource registry,
        IPolicyCacheStore store,
        IOptions<PolicyCacheOptions> options,
        TimeProvider clock,
        ILogger<CachedPolicyProvider> logger,
        PolicyCacheMetrics metrics)
    {
        _registry = registry;
        _store = store;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _metrics = metrics;
        _store.Invalidated += _ => _local.Clear();
    }

    /// <inheritdoc />
    public async Task<EffectivePolicyDto?> GetAsync(string principalId, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        if (_local.TryGetValue(principalId, out var local) && now < local.LocalExpiry)
        {
            Count("l1");
            return local.Entry.Policy;
        }

        var shared = await TryReadSharedAsync(principalId, cancellationToken);
        if (shared is not null && now - shared.FetchedAt < _options.RevalidateAfter)
        {
            Count("l2");
            return Remember(principalId, shared, now);
        }

        try
        {
            var fresh = new CachedPolicy(await _registry.FetchAsync(principalId, cancellationToken), now);
            await TryWriteSharedAsync(principalId, fresh, cancellationToken);
            Count("registry");
            return Remember(principalId, fresh, now);
        }
        catch (PolicyUnavailableException) when (shared?.Policy is not null && now - shared.FetchedAt < _options.HardTtl)
        {
            _logger.LogWarning("Registry unavailable; serving cached policy for agent {AgentId} fetched at {FetchedAt}.", shared.Policy.AgentId, shared.FetchedAt);
            Count("stale");
            return Remember(principalId, shared, now);
        }
    }

    /// <summary>
    /// Counts a lookup by the tier that answered it.
    /// </summary>
    private void Count(string source) => _metrics.Lookups.Add(1, new KeyValuePair<string, object?>("source", source));

    /// <summary>
    /// Stores an entry in L1 and returns its policy. Negative answers live only briefly.
    /// </summary>
    private EffectivePolicyDto? Remember(string principalId, CachedPolicy entry, DateTimeOffset now)
    {
        var ttl = entry.Policy is null ? _options.NegativeTtl : _options.LocalTtl;
        _local[principalId] = (entry, now + ttl);
        return entry.Policy;
    }

    /// <summary>
    /// Reads L2, treating store failures as a miss (the registry is then the source).
    /// </summary>
    private async Task<CachedPolicy?> TryReadSharedAsync(string principalId, CancellationToken cancellationToken)
    {
        try
        {
            return await _store.GetAsync(principalId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Policy cache read failed.");
            return null;
        }
    }

    /// <summary>
    /// Writes L2, logging (not failing) on store errors.
    /// </summary>
    private async Task TryWriteSharedAsync(string principalId, CachedPolicy entry, CancellationToken cancellationToken)
    {
        try
        {
            await _store.SetAsync(principalId, entry, entry.Policy is null ? _options.NegativeTtl : _options.HardTtl, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Policy cache write failed.");
        }
    }
}
