using Platform.Identity;

namespace Gateway.Core.Errors;

/// <summary>
/// JSON-RPC error codes the gateway returns when it refuses or cannot complete a call (contract-authorization structured rejection).
/// The gateway's own codes are application-defined (-31xxx), outside the JSON-RPC reserved range: MCP 2026-07-28
/// reserves -32020..-32099 for codes the specification defines and retires -32000..-32019 for new use. The
/// machine-readable contract is <c>error.data.reason</c>; codes only group reasons.
/// </summary>
public static class GatewayErrorCodes
{
    /// <summary>Caller identity missing or invalid.</summary>
    public const int Unauthorized = -31001;

    /// <summary>Caller authenticated but not permitted.</summary>
    public const int Forbidden = -31003;

    /// <summary>Session unknown, expired or bound to a different identity (legacy protocol revisions).</summary>
    public const int SessionInvalid = -31004;

    /// <summary>Rate ceiling exceeded.</summary>
    public const int RateLimited = -31029;

    /// <summary>A dependency the gateway needs to decide safely is unavailable (fail closed).</summary>
    public const int Unavailable = -31050;

    /// <summary>The backend MCP server failed or is unreachable.</summary>
    public const int BackendError = -31060;

    /// <summary>The result was withheld by inspection.</summary>
    public const int InspectionBlocked = -31070;

    /// <summary>MCP <c>HeaderMismatch</c>: mirrored HTTP headers are missing, malformed or differ from the body.</summary>
    public const int HeaderMismatch = -32020;

    /// <summary>MCP <c>MissingRequiredClientCapability</c>: the request needs a capability the client did not declare.</summary>
    public const int MissingRequiredClientCapability = -32021;

    /// <summary>MCP <c>UnsupportedProtocolVersion</c>: the declared protocol version is not supported.</summary>
    public const int UnsupportedProtocolVersion = -32022;
}

/// <summary>
/// Stable reason strings carried in <c>error.data.reason</c>.
/// </summary>
public static class GatewayReasons
{
    /// <summary>Actor token missing.</summary>
    public const string ActorTokenMissing = "actor_token_missing";

    /// <summary>Subject token missing.</summary>
    public const string SubjectTokenMissing = "subject_token_missing";

    /// <summary>A token failed validation.</summary>
    public const string TokenInvalid = IdentityReasons.TokenInvalid;

    /// <summary>The token issuer is not trusted for the presented role.</summary>
    public const string IssuerNotTrusted = IdentityReasons.IssuerNotTrusted;

    /// <summary>The issuer's metadata or signing keys are unreachable or older than the allowed age (fail closed).</summary>
    public const string IssuerMetadataUnavailable = IdentityReasons.IssuerMetadataUnavailable;

    /// <summary>A token was replayed: a single-use assertion presented twice, or a token bound to a different agent.</summary>
    public const string TokenReplayed = IdentityReasons.TokenReplayed;

    /// <summary>The subject's persona claim is not a recognized persona.</summary>
    public const string PersonaUnknown = IdentityReasons.PersonaUnknown;

    /// <summary>The token does not carry every scope its issuer is required to grant for the gateway (token-scopes).</summary>
    public const string ScopeInsufficient = IdentityReasons.ScopeInsufficient;

    /// <summary>The subject authenticated below the assurance level its persona requires (persona-assurance).</summary>
    public const string AssuranceInsufficient = IdentityReasons.AssuranceInsufficient;

    /// <summary>The subject token comes from an identity provider other than its persona's (persona-assurance).</summary>
    public const string PersonaProviderMismatch = IdentityReasons.PersonaProviderMismatch;

    /// <summary>The MCP session, or the person's authentication, is older than the agent's tier allows (session-limit).</summary>
    public const string SessionLimitExceeded = IdentityReasons.SessionLimitExceeded;

    /// <summary>A call to a writing tool lacks a valid approval token from the person (write-approval).</summary>
    public const string HumanApprovalRequired = "human_approval_required";

    /// <summary>A token claim carries sensitive data, which tokens must never convey (token-claim-screening).</summary>
    public const string TokenClaimsSensitive = "token_claims_sensitive";

    /// <summary>Session id unknown or expired.</summary>
    public const string SessionUnknown = "session_unknown";

    /// <summary>Session presented with a different agent identity or environment.</summary>
    public const string SessionMismatch = "session_mismatch";

    /// <summary>Request without a session id after initialization.</summary>
    public const string SessionRequired = "session_required";

    /// <summary>Unsupported or missing MCP protocol version.</summary>
    public const string ProtocolVersionUnsupported = "protocol_version_unsupported";

    /// <summary>The agent identity is not registered.</summary>
    public const string AgentNotRegistered = "agent_not_registered";

    /// <summary>The agent is registered for a different environment.</summary>
    public const string EnvironmentMismatch = IdentityReasons.EnvironmentMismatch;

    /// <summary>The agent is not in the Active lifecycle state.</summary>
    public const string AgentNotActive = "agent_not_active";

    /// <summary>The agent's identity in this environment is suspended or disabled (ADR-0012).</summary>
    public const string IdentityNotActive = "identity_not_active";

    /// <summary>No enforceable grant covers the call.</summary>
    public const string NotGranted = "not_granted";

    /// <summary>The JSON-RPC method does not exist in the request's protocol era.</summary>
    public const string MethodUnknown = "method_unknown";

    /// <summary>The tool is unknown to this agent's view.</summary>
    public const string ToolUnknown = "tool_unknown";

    /// <summary>The prompt is unknown to this agent's view.</summary>
    public const string PromptUnknown = "prompt_unknown";

    /// <summary>No single granted resource covers the requested URI.</summary>
    public const string ResourceUnknown = "resource_unknown";

    /// <summary>A server returned resource contents outside the resource that was read.</summary>
    public const string ResourceScopeViolation = "resource_scope_violation";

    /// <summary>Policy could not be obtained and the cache has expired.</summary>
    public const string PolicyUnavailable = "policy_unavailable";

    /// <summary>The agent is denied by an enforcement action (EP-01).</summary>
    public const string AgentDenied = "agent_denied";

    /// <summary>All agents are denied (global kill switch).</summary>
    public const string DenyAll = "deny_all";

    /// <summary>The agent is suspended.</summary>
    public const string AgentSuspended = "agent_suspended";

    /// <summary>A rate ceiling was exceeded.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>Credential exchange for the backend failed.</summary>
    public const string CredentialExchangeFailed = "credential_exchange_failed";

    /// <summary>The third-party credential the gateway injects for the backend is unavailable (ID-07, fail closed).</summary>
    public const string CredentialInjectionFailed = "credential_injection_failed";

    /// <summary>The backend failed or timed out.</summary>
    public const string BackendUnavailable = "backend_unavailable";

    /// <summary>The backend's reply exceeded a bound (size or item count, MS-F09); nothing partial is returned.</summary>
    public const string UpstreamBoundExceeded = "upstream_bound_exceeded";

    /// <summary>The agent closed the connection before the request completed (audit only).</summary>
    public const string ClientAborted = "client_aborted";

    /// <summary>The backend advertised a tool definition that differs from the pinned manifest.</summary>
    public const string ManifestMismatch = "manifest_mismatch";

    /// <summary>The arguments or result did not match the registered schema.</summary>
    public const string SchemaViolation = "schema_violation";

    /// <summary>The result was blocked by sensitive-data or injection inspection.</summary>
    public const string InspectionBlocked = "inspection_blocked";

    /// <summary>Inspection cannot run as the active profiles require (missing settings or detector pack); fail closed.</summary>
    public const string InspectionUnavailable = "inspection_unavailable";

    /// <summary>Audit could not be recorded, so the call is refused.</summary>
    public const string AuditUnavailable = "audit_unavailable";

    /// <summary>Mirrored MCP request headers are missing, malformed or differ from the body.</summary>
    public const string HeaderMismatch = "header_mismatch";

    /// <summary>The required per-request <c>_meta</c> fields are missing or malformed.</summary>
    public const string RequestMetadataInvalid = "request_metadata_invalid";

    /// <summary>The request's <c>Origin</c> is not allowed (DNS-rebinding protection).</summary>
    public const string OriginNotAllowed = "origin_not_allowed";

    /// <summary>A multi round-trip <c>requestState</c> is malformed, expired, tampered with or bound to another caller or request.</summary>
    public const string RequestStateInvalid = "request_state_invalid";

    /// <summary>A backend asked the agent for input the gateway does not relay (kind, mode or undeclared capability).</summary>
    public const string InputRequestRefused = "input_request_refused";

    /// <summary>Audit marker: the call returned an interim multi round-trip result asking the agent for input.</summary>
    public const string InputRequired = "input_required";

    /// <summary>Too many concurrent <c>subscriptions/listen</c> streams for the agent.</summary>
    public const string SubscriptionLimit = "subscription_limit";
}
