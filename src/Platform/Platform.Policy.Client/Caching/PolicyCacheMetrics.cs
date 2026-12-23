using System.Diagnostics.Metrics;

namespace Platform.Policy.Client.Caching;

/// <summary>
/// The counter that <see cref="CachedPolicyProvider"/> records lookups on, tagged by the tier that answered
/// (<c>l1</c>, <c>l2</c>, <c>registry</c>, <c>stale</c>). Each gateway supplies its own, so the metric keeps its name.
/// </summary>
/// <param name="Lookups">Lookup counter.</param>
public sealed record PolicyCacheMetrics(Counter<long> Lookups);
