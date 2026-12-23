using System.Collections.Concurrent;
using Gateway.Core.Forwarding;
using Microsoft.Extensions.Options;

namespace Gateway.Identity.Exchange;

/// <summary>
/// Exchanged tokens, held in this process's memory only, never in Redis or on disk (ADR-0002), so a cache hit adds
/// no I/O. Concurrent misses for one key share a single exchange. An entry is reused until the earliest of: exchanged
/// token expiry minus skew, the subject token's expiry, and the maximum TTL. Failures are never cached.
/// </summary>
/// <param name="options">Exchange options.</param>
/// <param name="clock">Time source.</param>
public sealed class ExchangedTokenCache(IOptions<TokenExchangeOptions> options, TimeProvider clock) : IAgentCredentialCache
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Number of entries (for tests and metrics).</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Returns a cached token or performs (or joins) the exchange.
    /// </summary>
    /// <param name="key">Cache key (hash of subject token, actor token, audience and scope).</param>
    /// <param name="agentId">Agent the token was obtained for (for eviction).</param>
    /// <param name="notAfter">Latest reuse time (the subject token's expiry).</param>
    /// <param name="exchange">Performs the exchange.</param>
    /// <returns>The token.</returns>
    public async Task<ExchangedToken> GetOrExchangeAsync(string key, Guid agentId, DateTimeOffset notAfter, Func<Task<ExchangedToken>> exchange)
    {
        var settings = options.Value;
        if (settings.MaxCacheTtl <= TimeSpan.Zero) return await exchange();

        var now = clock.GetUtcNow();
        if (_entries.TryGetValue(key, out var existing) && (existing.ReuseUntil is null || existing.ReuseUntil > now))
        {
            return await Await(key, existing);
        }

        if (_entries.Count >= settings.MaxCacheEntries) Purge(now);
        var entry = new Entry(agentId, new Lazy<Task<ExchangedToken>>(exchange));
        entry = existing is null ? _entries.GetOrAdd(key, entry) : _entries.TryUpdate(key, entry, existing) ? entry : _entries.GetOrAdd(key, entry);
        var token = await Await(key, entry);
        entry.ReuseUntil ??= Min(token.ExpiresAt - settings.ExpirySkew, notAfter, now + settings.MaxCacheTtl);
        return token;
    }

    /// <inheritdoc />
    public void EvictAgent(Guid agentId)
    {
        foreach (var (key, entry) in _entries)
        {
            if (entry.AgentId == agentId) _entries.TryRemove(key, out _);
        }
    }

    /// <inheritdoc />
    public void Clear() => _entries.Clear();

    /// <summary>
    /// Awaits an entry's exchange, removing it if the exchange failed so the next call retries.
    /// </summary>
    private async Task<ExchangedToken> Await(string key, Entry entry)
    {
        try
        {
            return await entry.Exchange.Value;
        }
        catch
        {
            _entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            throw;
        }
    }

    /// <summary>
    /// Drops entries past their reuse time.
    /// </summary>
    private void Purge(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (entry.ReuseUntil <= now) _entries.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Returns the earliest of three times.
    /// </summary>
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b, DateTimeOffset c) => new[] { a, b, c }.Min();

    /// <summary>
    /// One cached (or in-flight) exchange.
    /// </summary>
    /// <param name="agentId">Agent the token belongs to.</param>
    /// <param name="exchange">The single shared exchange.</param>
    private sealed class Entry(Guid agentId, Lazy<Task<ExchangedToken>> exchange)
    {
        /// <summary>Agent the token belongs to.</summary>
        public Guid AgentId => agentId;

        /// <summary>The single shared exchange.</summary>
        public Lazy<Task<ExchangedToken>> Exchange => exchange;

        /// <summary>Reuse deadline, set when the exchange completes.</summary>
        public DateTimeOffset? ReuseUntil { get; set; }
    }
}
