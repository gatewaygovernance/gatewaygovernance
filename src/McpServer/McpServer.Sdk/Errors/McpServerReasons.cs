using Platform.Identity;

namespace McpServer.Sdk.Errors;

/// <summary>
/// Machine-readable reasons a connector refuses a call (MS-F06). They reuse the gateway's names where the meaning is
/// the same, so an agent handles a refusal identically whichever hop made it (docs/api/error-contract.md).
/// </summary>
public static class McpServerReasons
{
    /// <summary>The request did not come over the gateway's mutual-TLS channel (MS-05).</summary>
    public const string GatewayChannelRequired = "gateway_channel_required";

    /// <summary>No bearer token.</summary>
    public const string ActorTokenMissing = "actor_token_missing";

    /// <summary>No subject token (passthrough) or agent principal (token exchange).</summary>
    public const string SubjectTokenMissing = "subject_token_missing";

    /// <summary>A token failed validation.</summary>
    public const string TokenInvalid = IdentityReasons.TokenInvalid;

    /// <summary>The token was issued for another audience (MS-01).</summary>
    public const string AudienceMismatch = "audience_mismatch";

    /// <summary>The token lacks the tool's scope (MS-10).</summary>
    public const string ScopeInsufficient = IdentityReasons.ScopeInsufficient;

    /// <summary>The call carries no persona.</summary>
    public const string PersonaMissing = "persona_missing";

    /// <summary>The agent identity is not registered.</summary>
    public const string AgentNotRegistered = "agent_not_registered";

    /// <summary>The agent is registered for another environment.</summary>
    public const string EnvironmentMismatch = "environment_mismatch";

    /// <summary>The agent is not active.</summary>
    public const string AgentNotActive = "agent_not_active";

    /// <summary>The agent's identity is not active.</summary>
    public const string IdentityNotActive = "identity_not_active";

    /// <summary>The agent is suspended or denied by an enforcement action (EP-01, next-call deny).</summary>
    public const string AgentDenied = "agent_denied";

    /// <summary>The person's persona holds no grant for the tool in the agent's access contract (MS-02).</summary>
    public const string NotGranted = "not_granted";

    /// <summary>The tool is not in this connector's catalog entry, or is not attested.</summary>
    public const string ToolUnknown = "tool_unknown";

    /// <summary>The tool's definition differs from the one pinned in the catalog (MS-08).</summary>
    public const string ManifestMismatch = "manifest_mismatch";

    /// <summary>The request is not a well-formed MCP request.</summary>
    public const string RequestInvalid = "request_invalid";

    /// <summary>The tool's own rate limit is exhausted (MS-10).</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>The access contract could not be read and no valid cached copy exists (fail closed).</summary>
    public const string PolicyUnavailable = "policy_unavailable";

    /// <summary>The issuer's metadata or keys are unreachable (fail closed).</summary>
    public const string IssuerMetadataUnavailable = IdentityReasons.IssuerMetadataUnavailable;

    /// <summary>Audit could not be recorded, so the call is refused.</summary>
    public const string AuditUnavailable = "audit_unavailable";

    /// <summary>A domain system the tool depends on failed.</summary>
    public const string UpstreamUnavailable = "upstream_unavailable";

    /// <summary>The tool failed unexpectedly.</summary>
    public const string ToolFailed = "tool_failed";
}

/// <summary>
/// The four error classes of the platform error contract, plus the outcome classes of telemetry.
/// </summary>
public static class McpServerReasonClasses
{
    /// <summary>Do not retry: fix the identity, grant or lifecycle state.</summary>
    public const string Authorization = "authorization";

    /// <summary>Do not retry unchanged: fix the request.</summary>
    public const string Validation = "validation";

    /// <summary>Retry later with backoff.</summary>
    public const string Upstream = "upstream";

    /// <summary>Retry after the advertised delay.</summary>
    public const string RateLimit = "rate_limit";

    /// <summary>Outcome class of an allowed call.</summary>
    public const string Ok = "ok";

    /// <summary>Outcome class of an unexpected failure.</summary>
    public const string Internal = "internal";

    private static readonly IReadOnlyDictionary<string, string> Classes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [McpServerReasons.GatewayChannelRequired] = Authorization,
        [McpServerReasons.ActorTokenMissing] = Authorization,
        [McpServerReasons.SubjectTokenMissing] = Authorization,
        [McpServerReasons.TokenInvalid] = Authorization,
        [McpServerReasons.AudienceMismatch] = Authorization,
        [McpServerReasons.ScopeInsufficient] = Authorization,
        [McpServerReasons.PersonaMissing] = Authorization,
        [McpServerReasons.AgentNotRegistered] = Authorization,
        [McpServerReasons.EnvironmentMismatch] = Authorization,
        [McpServerReasons.AgentNotActive] = Authorization,
        [McpServerReasons.IdentityNotActive] = Authorization,
        [McpServerReasons.AgentDenied] = Authorization,
        [McpServerReasons.NotGranted] = Authorization,
        [IdentityReasons.IssuerNotTrusted] = Authorization,
        [IdentityReasons.PersonaUnknown] = Authorization,
        [IdentityReasons.TokenReplayed] = Authorization,
        [McpServerReasons.ToolUnknown] = Validation,
        [McpServerReasons.RequestInvalid] = Validation,
        [McpServerReasons.ManifestMismatch] = Upstream,
        [McpServerReasons.PolicyUnavailable] = Upstream,
        [McpServerReasons.IssuerMetadataUnavailable] = Upstream,
        [McpServerReasons.AuditUnavailable] = Upstream,
        [McpServerReasons.UpstreamUnavailable] = Upstream,
        [McpServerReasons.RateLimited] = RateLimit,
    };

    /// <summary>Every classified reason.</summary>
    public static IReadOnlyCollection<string> Reasons => (IReadOnlyCollection<string>)Classes.Keys;

    /// <summary>
    /// Returns a reason's class.
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <returns>One of the four classes, or <see cref="Internal"/> for an unknown reason.</returns>
    public static string ClassOf(string? reason) => reason is not null && Classes.TryGetValue(reason, out var value) ? value : Internal;
}
