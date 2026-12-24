namespace Gateway.Core;

/// <summary>
/// Core gateway settings bound from the <c>Gateway</c> section. Defaults are the secure production values.
/// </summary>
public sealed class GatewayOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Gateway";

    /// <summary>Environment this gateway serves (prod, staging, dev). Agents registered for another environment are refused.</summary>
    public string Environment { get; set; } = "prod";

    /// <summary>Public base URL (used for OAuth protected-resource metadata).</summary>
    public string PublicBaseUrl { get; set; } = "https://localhost";

    /// <summary>
    /// MCP protocol revisions accepted. Modern revisions (2026-07-28 and later) are served statelessly; legacy revisions
    /// through an <c>initialize</c> session, which offers the newest legacy revision when asked for an unsupported one.
    /// </summary>
    public List<string> SupportedProtocolVersions { get; set; } = ["2026-07-28", "2025-11-25", "2025-06-18"];

    /// <summary>
    /// Browser origins allowed to call the MCP endpoint. Empty (the default) refuses every request that carries an
    /// <c>Origin</c> header: agents are services, so a browser origin indicates DNS rebinding or a misrouted client.
    /// </summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Freshness hint (<c>ttlMs</c>) for <c>tools/list</c> and <c>server/discover</c> results on modern revisions.</summary>
    public TimeSpan ListResultTtl { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Longest a <c>subscriptions/listen</c> stream stays open (it also ends when either token expires).</summary>
    public TimeSpan MaxSubscriptionDuration { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Interval of SSE keep-alive comments on subscription streams.</summary>
    public TimeSpan SubscriptionKeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Concurrent subscription streams per agent on one gateway replica.</summary>
    public int MaxSubscriptionsPerAgent { get; set; } = 4;

    /// <summary>Idle timeout for sessions.</summary>
    public TimeSpan SessionIdleTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Absolute session lifetime.</summary>
    public TimeSpan SessionMaxLifetime { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Largest accepted request body.</summary>
    public int MaxRequestBytes { get; set; } = 1_048_576;

    /// <summary>Header carrying the subject (human) token.</summary>
    public string SubjectTokenHeader { get; set; } = "X-Subject-Token";

    /// <summary>
    /// Platform switch for migration shadow mode (plan item 7.2). Off by default: shadow periods in contracts take effect
    /// only where the platform explicitly allows them (pilot environments during migration waves).
    /// </summary>
    [Obsolete("ADR-0011: set allowPolicyOverrides on contract-authorization and rate-limits in the controls file.")]
    public bool AllowShadowMode { get; set; }

    /// <summary>Gateway name reported in <c>initialize</c>, <c>server/discover</c> and result <c>_meta</c>.</summary>
    public string ServerName { get; set; } = "mcp-gateway";

    /// <summary>Gateway version reported alongside <see cref="ServerName"/>.</summary>
    public string ServerVersion { get; set; } = "0.1.0";
}
