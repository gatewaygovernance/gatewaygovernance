namespace Platform.Identity;

/// <summary>
/// Machine-readable reasons for <see cref="IdentityRejection"/>. Gateways publish them unchanged in their error data
/// and audit events.
/// </summary>
public static class IdentityReasons
{
    /// <summary>A token failed validation.</summary>
    public const string TokenInvalid = "token_invalid";

    /// <summary>The token issuer is not trusted for the presented role.</summary>
    public const string IssuerNotTrusted = "issuer_not_trusted";

    /// <summary>The issuer's metadata or signing keys are unreachable or older than the allowed age (fail closed).</summary>
    public const string IssuerMetadataUnavailable = "issuer_metadata_unavailable";

    /// <summary>A token was replayed: a single-use assertion presented twice, or a token bound to a different agent.</summary>
    public const string TokenReplayed = "token_replayed";

    /// <summary>The subject's persona claim is not a recognized persona.</summary>
    public const string PersonaUnknown = "persona_unknown";

    /// <summary>The token does not carry every scope its issuer is required to grant for the gateway (token-scopes).</summary>
    public const string ScopeInsufficient = "scope_insufficient";

    /// <summary>The token names a different environment from the gateway's.</summary>
    public const string EnvironmentMismatch = "environment_mismatch";

    /// <summary>The subject authenticated below the assurance level its persona requires (persona-assurance).</summary>
    public const string AssuranceInsufficient = "assurance_insufficient";

    /// <summary>The subject token comes from an identity provider other than its persona's (persona-assurance).</summary>
    public const string PersonaProviderMismatch = "persona_provider_mismatch";

    /// <summary>The MCP session, or the person's authentication, is older than the agent's tier allows (session-limit).</summary>
    public const string SessionLimitExceeded = "session_limit_exceeded";
}
