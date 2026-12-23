namespace Platform.Policy.Client.Caching;

/// <summary>
/// Policy cache timings, bound from <c>PolicyCache</c>. With invalidation events, changes apply within seconds; without
/// them (events lost), <see cref="RevalidateAfter"/> plus <see cref="LocalTtl"/> still bound staleness well under the
/// 60-second propagation requirement (RG-N02).
/// </summary>
public sealed class PolicyCacheOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "PolicyCache";

    /// <summary>In-process (L1) lifetime.</summary>
    public TimeSpan LocalTtl { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Age after which a shared (L2) entry is revalidated with the registry.</summary>
    public TimeSpan RevalidateAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Age after which a cached policy is no longer used even if the registry is unreachable; after this the gateway
    /// fails closed (RG-N01).
    /// </summary>
    public TimeSpan HardTtl { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Lifetime of a cached "not registered" answer.</summary>
    public TimeSpan NegativeTtl { get; set; } = TimeSpan.FromSeconds(5);
}
