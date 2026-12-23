namespace Platform.State;

/// <summary>
/// Where the gateway keeps shared state (sessions, policy cache, enforcement levels, rate counters), bound from
/// <c>State</c>. Redis is required whenever more than one replica runs (MG-O01).
/// </summary>
public sealed class StateStoreOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "State";

    /// <summary>Store kind.</summary>
    public StateStoreKind Store { get; set; } = StateStoreKind.Redis;

    /// <summary>Redis connection string (TLS and access key / Entra auth in Azure).</summary>
    public string? RedisConnectionString { get; set; }

    /// <summary>Must be set to permit in-memory state (single-instance development and tests only).</summary>
    public bool AllowInMemory { get; set; }

    /// <summary>
    /// Returns whether Redis should be used, failing when in-memory state is selected without explicit permission.
    /// </summary>
    /// <returns><c>true</c> for Redis, <c>false</c> for permitted in-memory state.</returns>
    /// <exception cref="InvalidOperationException">When in-memory is selected but not allowed.</exception>
    public bool UseRedis() => Store switch
    {
        StateStoreKind.Redis => true,
        StateStoreKind.InMemory when AllowInMemory => false,
        _ => throw new InvalidOperationException("In-memory state requires State:AllowInMemory=true (development only)."),
    };
}

/// <summary>
/// Shared-state store kinds.
/// </summary>
public enum StateStoreKind
{
    /// <summary>Redis (production, HA).</summary>
    Redis,

    /// <summary>Process memory (development and tests only).</summary>
    InMemory,
}
