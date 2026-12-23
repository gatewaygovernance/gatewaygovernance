using Microsoft.IdentityModel.Protocols;

namespace Platform.Identity.Providers.Metadata;

/// <summary>
/// An issuer's metadata (discovery document and signing keys) with explicit freshness rules (plan item 3.10):
/// <list type="bullet">
/// <item>younger than the refresh interval: served from memory;</item>
/// <item>older, but within the maximum age: served while one background refresh runs (outages are ridden out);</item>
/// <item>older than the maximum age, or never fetched: refreshed inline, and if that fails the issuer fails closed (503)
/// while other issuers keep working.</item>
/// </list>
/// An unknown signing key id forces an inline refresh (key rollover), at most once per <see cref="ForcedRefreshInterval"/>
/// so tokens with random key ids cannot make the gateway hammer the IdP. After a failed fetch, retries wait
/// <see cref="FailureBackoff"/>.
/// </summary>
/// <typeparam name="T">Metadata type.</typeparam>
public sealed class MetadataSource<T> where T : class
{
    /// <summary>Minimum time between forced (unknown key id) refreshes.</summary>
    public static readonly TimeSpan ForcedRefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>Minimum time between fetch attempts after a failure.</summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(30);

    private readonly string _address;
    private readonly IConfigurationRetriever<T> _retriever;
    private readonly IDocumentRetriever _documents;
    private readonly IdentityProviderOptions _options;
    private readonly TimeProvider _clock;
    private readonly Func<T, int> _keyCount;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private Snapshot? _current;
    private long _nextAttemptTicks;
    private long _lastForcedTicks;
    private int _backgroundRefreshing;

    /// <summary>
    /// Creates the source.
    /// </summary>
    /// <param name="address">Metadata URL.</param>
    /// <param name="retriever">Parser for the metadata document.</param>
    /// <param name="options">Provider options (HTTPS requirement, refresh interval, maximum age).</param>
    /// <param name="context">Build context (HTTP client, clock).</param>
    /// <param name="keyCount">Returns the number of signing keys in a metadata instance (for health).</param>
    public MetadataSource(
        string address,
        IConfigurationRetriever<T> retriever,
        IdentityProviderOptions options,
        IdentityProviderBuildContext context,
        Func<T, int> keyCount)
    {
        _address = address;
        _retriever = retriever;
        _documents = new HttpDocumentRetriever(context.MetadataClient()) { RequireHttps = options.RequireHttpsMetadata };
        _options = options;
        _clock = context.Clock;
        _keyCount = keyCount;
    }

    /// <summary>When metadata was last retrieved successfully, or <c>null</c> if never.</summary>
    public DateTimeOffset? LastRefreshed => Volatile.Read(ref _current)?.FetchedAt;

    /// <summary>
    /// Returns usable metadata, failing closed when it is unavailable or too old.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The metadata.</returns>
    /// <exception cref="IdentityRejection">503 <c>issuer_metadata_unavailable</c>.</exception>
    public async Task<T> GetAsync(CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref _current);
        var age = current is null ? TimeSpan.MaxValue : _clock.GetUtcNow() - current.FetchedAt;
        if (age < _options.MetadataRefreshInterval) return current!.Value;
        if (age <= _options.MaxMetadataAge)
        {
            RefreshInBackground();
            return current!.Value;
        }

        return await RefreshAsync(current, cancellationToken)
               ?? throw IdentityRejection.Unavailable(
                   IdentityReasons.IssuerMetadataUnavailable,
                   $"Identity provider '{_options.Id}' metadata {(current is null ? "is unavailable" : "is older than the allowed maximum age")}.");
    }

    /// <summary>
    /// Refreshes inline because a token named a key the cached metadata does not have (key rollover).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>New metadata, or <c>null</c> when throttled or the fetch failed.</returns>
    public async Task<T?> ForceRefreshAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastForcedTicks);
        if (now - last < ForcedRefreshInterval.Ticks || Interlocked.CompareExchange(ref _lastForcedTicks, now, last) != last) return null;

        var before = Volatile.Read(ref _current);
        var after = await RefreshAsync(before, cancellationToken);
        return ReferenceEquals(after, before?.Value) ? null : after;
    }

    /// <summary>
    /// Reports whether metadata is reachable and fresh enough to use.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Health with metadata age and key count (no secrets).</returns>
    public async Task<ProviderHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            var configuration = await GetAsync(cancellationToken);
            var age = _clock.GetUtcNow() - LastRefreshed!.Value;
            var keys = _keyCount(configuration);
            return new ProviderHealth(_options.Id, keys > 0, $"{keys} signing key(s), metadata age {age.TotalMinutes:F0} min");
        }
        catch (IdentityRejection)
        {
            return new ProviderHealth(_options.Id, false, "metadata unavailable or stale");
        }
    }

    /// <summary>
    /// Fetches metadata once (single-flight), unless another caller already replaced <paramref name="seen"/> or a recent
    /// failure is backing off.
    /// </summary>
    /// <returns>Current metadata after the attempt, or <c>null</c> when there is none usable.</returns>
    private async Task<T?> RefreshAsync(Snapshot? seen, CancellationToken cancellationToken)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var current = _current;
            if (!ReferenceEquals(current, seen)) return current?.Value;
            if (_clock.GetUtcNow().UtcTicks < _nextAttemptTicks) return Usable(current);

            try
            {
                var value = await _retriever.GetConfigurationAsync(_address, _documents, cancellationToken);
                Volatile.Write(ref _current, new Snapshot(value, _clock.GetUtcNow()));
                return value;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _nextAttemptTicks = (_clock.GetUtcNow() + FailureBackoff).UtcTicks;
                return Usable(current);
            }
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Starts one background refresh if none is running.
    /// </summary>
    private void RefreshInBackground()
    {
        if (Interlocked.CompareExchange(ref _backgroundRefreshing, 1, 0) != 0) return;
        var seen = Volatile.Read(ref _current);
        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync(seen, CancellationToken.None);
            }
            finally
            {
                Volatile.Write(ref _backgroundRefreshing, 0);
            }
        });
    }

    /// <summary>
    /// Returns metadata still within the maximum age, or <c>null</c>.
    /// </summary>
    private T? Usable(Snapshot? snapshot) =>
        snapshot is not null && _clock.GetUtcNow() - snapshot.FetchedAt <= _options.MaxMetadataAge ? snapshot.Value : null;

    /// <summary>
    /// Metadata and when it was fetched.
    /// </summary>
    /// <param name="Value">Metadata.</param>
    /// <param name="FetchedAt">Fetch time.</param>
    private sealed record Snapshot(T Value, DateTimeOffset FetchedAt);
}
