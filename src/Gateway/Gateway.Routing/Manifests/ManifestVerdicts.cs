using System.Collections.Concurrent;
using System.Text.Json;
using StackExchange.Redis;

namespace Gateway.Routing.Manifests;

/// <summary>
/// Whether a catalog tool, as its server currently advertises it, matches the pinned manifest.
/// </summary>
public enum ManifestStatus
{
    /// <summary>Advertised exactly as pinned.</summary>
    Verified,

    /// <summary>Advertised with a different name, description or schema than pinned: withheld (rug-pull).</summary>
    Mismatch,

    /// <summary>Not advertised by the server at all: withheld (calls could not succeed).</summary>
    Missing,
}

/// <summary>
/// Verification results for one server manifest, shared by all replicas. Keyed by a fingerprint of the server version
/// and pinned hashes, so a re-registration starts fresh automatically.
/// </summary>
public interface IManifestVerdictStore
{
    /// <summary>
    /// Returns the stored verdicts, or <c>null</c> when the server has not been verified recently.
    /// </summary>
    /// <param name="fingerprint">Server manifest fingerprint.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool name to status.</returns>
    Task<IReadOnlyDictionary<string, ManifestStatus>?> GetAsync(string fingerprint, CancellationToken cancellationToken);

    /// <summary>
    /// Stores verdicts.
    /// </summary>
    /// <param name="fingerprint">Server manifest fingerprint.</param>
    /// <param name="verdicts">Tool name to status.</param>
    /// <param name="ttl">How long the verdicts are reused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task completing when stored.</returns>
    Task SetAsync(string fingerprint, IReadOnlyDictionary<string, ManifestStatus> verdicts, TimeSpan ttl, CancellationToken cancellationToken);
}

/// <summary>
/// Redis verdict store.
/// </summary>
/// <param name="redis">Redis connection.</param>
public sealed class RedisManifestVerdictStore(IConnectionMultiplexer redis) : IManifestVerdictStore
{
    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, ManifestStatus>?> GetAsync(string fingerprint, CancellationToken cancellationToken)
    {
        var value = await redis.GetDatabase().StringGetAsync(Key(fingerprint));
        return value.IsNull ? null : JsonSerializer.Deserialize<Dictionary<string, ManifestStatus>>(value.ToString());
    }

    /// <inheritdoc />
    public Task SetAsync(string fingerprint, IReadOnlyDictionary<string, ManifestStatus> verdicts, TimeSpan ttl, CancellationToken cancellationToken) =>
        redis.GetDatabase().StringSetAsync(Key(fingerprint), JsonSerializer.Serialize(verdicts), ttl);

    /// <summary>
    /// Redis key for a fingerprint.
    /// </summary>
    private static string Key(string fingerprint) => $"gw:manifest:{fingerprint}";
}

/// <summary>
/// Process-local verdict store (single instance development and tests).
/// </summary>
/// <param name="clock">Time source.</param>
public sealed class InMemoryManifestVerdictStore(TimeProvider clock) : IManifestVerdictStore
{
    private readonly ConcurrentDictionary<string, (IReadOnlyDictionary<string, ManifestStatus> Verdicts, DateTimeOffset Expires)> _verdicts = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<string, ManifestStatus>?> GetAsync(string fingerprint, CancellationToken cancellationToken) =>
        Task.FromResult(_verdicts.TryGetValue(fingerprint, out var entry) && entry.Expires > clock.GetUtcNow() ? entry.Verdicts : null);

    /// <inheritdoc />
    public Task SetAsync(string fingerprint, IReadOnlyDictionary<string, ManifestStatus> verdicts, TimeSpan ttl, CancellationToken cancellationToken)
    {
        _verdicts[fingerprint] = (verdicts, clock.GetUtcNow() + ttl);
        return Task.CompletedTask;
    }
}
