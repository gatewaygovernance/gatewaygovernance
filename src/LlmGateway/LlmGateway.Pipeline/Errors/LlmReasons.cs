using Platform.Identity;

namespace LlmGateway.Pipeline.Errors;

/// <summary>
/// Machine-readable reasons, sent as <c>error.code</c> and recorded in audit. Identity reasons are shared with the MCP
/// gateway through <see cref="IdentityReasons"/>.
/// </summary>
public static class LlmReasons
{
    /// <summary>No agent credential was presented.</summary>
    public const string CredentialMissing = "credential_missing";

    /// <summary>The virtual key is unknown, revoked or expired.</summary>
    public const string CredentialInvalid = "credential_invalid";

    /// <summary>Virtual keys could not be checked (fail closed).</summary>
    public const string CredentialUnavailable = "credential_unavailable";

    /// <summary>A token failed validation.</summary>
    public const string TokenInvalid = IdentityReasons.TokenInvalid;

    /// <summary>A token's claims carry sensitive data (token-claim-screening).</summary>
    public const string TokenClaimsSensitive = "token_claims_sensitive";

    /// <summary>The agent's tier requires workload identity, not a virtual key (workload-identity).</summary>
    public const string WorkloadIdentityRequired = "workload_identity_required";

    /// <summary>The subject authenticated below the assurance level its persona requires (persona-assurance).</summary>
    public const string AssuranceInsufficient = IdentityReasons.AssuranceInsufficient;

    /// <summary>The subject token comes from an identity provider other than its persona's (persona-assurance).</summary>
    public const string PersonaProviderMismatch = IdentityReasons.PersonaProviderMismatch;

    /// <summary>The person's authentication is older than the agent's tier allows (session-limit).</summary>
    public const string SessionLimitExceeded = IdentityReasons.SessionLimitExceeded;

    /// <summary>The audit pipeline is not accepting events (fail closed).</summary>
    public const string AuditUnavailable = "audit_unavailable";

    /// <summary>Policy or the model allowlist could not be obtained (fail closed).</summary>
    public const string PolicyUnavailable = "policy_unavailable";

    /// <summary>The credential's principal is not a registered agent.</summary>
    public const string AgentNotRegistered = "agent_not_registered";

    /// <summary>The agent is registered for a different environment.</summary>
    public const string EnvironmentMismatch = IdentityReasons.EnvironmentMismatch;

    /// <summary>The agent is not Active.</summary>
    public const string AgentNotActive = "agent_not_active";

    /// <summary>The agent's identity in this environment is not Active.</summary>
    public const string IdentityNotActive = "identity_not_active";

    /// <summary>An operator denied the agent.</summary>
    public const string AgentDenied = "agent_denied";

    /// <summary>The agent is suspended.</summary>
    public const string AgentSuspended = "agent_suspended";

    /// <summary>An operator denied every call.</summary>
    public const string DenyAll = "deny_all";

    /// <summary>The request is malformed or uses an unknown field.</summary>
    public const string RequestInvalid = "request_invalid";

    /// <summary>The request body or input exceeds a limit.</summary>
    public const string RequestTooLarge = "request_too_large";

    /// <summary>The request asks for a provider-hosted tool or provider-side state (provider-hosted-features).</summary>
    public const string FeatureRefused = "feature_refused";

    /// <summary>The request carries content the guardrail cannot inspect (uninspectable-content).</summary>
    public const string ModalityRefused = "modality_refused";

    /// <summary>The model is not in the agent's allowlist (contract-authorization).</summary>
    public const string ModelNotAllowed = "model_not_allowed";

    /// <summary>No provider binding serves the model and version.</summary>
    public const string ModelUnbound = "model_unbound";

    /// <summary>The requested output limit is above the binding's maximum.</summary>
    public const string OutputLimitExceeded = "output_limit_exceeded";

    /// <summary>A rate ceiling was reached (rate-limits).</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>A budget has no room for the call (budgets).</summary>
    public const string BudgetExhausted = "budget_exhausted";

    /// <summary>The budget store is unreachable (fail closed).</summary>
    public const string BudgetUnavailable = "budget_unavailable";

    /// <summary>A spend budget's currency is not priced by the binding.</summary>
    public const string BudgetCurrencyUnpriced = "budget_currency_unpriced";

    /// <summary>Prompt inspection blocked the call (prompt-inspection).</summary>
    public const string PromptBlocked = "prompt_blocked";

    /// <summary>Completion inspection blocked the answer (completion-inspection).</summary>
    public const string CompletionBlocked = "completion_blocked";

    /// <summary>Content-safety filtering withheld the answer (content-safety).</summary>
    public const string ContentUnsafe = "content_unsafe";

    /// <summary>Detected data does not fit the model's data classes (data-model-fit).</summary>
    public const string DataClassMismatch = "data_class_mismatch";

    /// <summary>A regulated finding in a non-production environment (nonprod-data).</summary>
    public const string RegulatedDataOutsideProduction = "regulated_data_outside_production";

    /// <summary>A regulated finding on a call without a subject token, the <c>system</c> persona (resolved question 3).</summary>
    public const string RegulatedDataWithoutSubject = "regulated_data_without_subject";

    /// <summary>A call without a subject token, while the contract grants or budgets nothing to the <c>system</c> persona (resolved question 3).</summary>
    public const string SystemPersonaNotGranted = "system_persona_not_granted";

    /// <summary>Every binding of the model was unreachable or failing.</summary>
    public const string UpstreamUnavailable = "upstream_unavailable";

    /// <summary>The provider refused or failed the call.</summary>
    public const string UpstreamError = "upstream_error";

    /// <summary>The provider did not answer in time.</summary>
    public const string UpstreamTimeout = "upstream_timeout";

    /// <summary>The agent closed the connection before the call completed (a stream may have released part of an answer).</summary>
    public const string ClientAborted = "client_aborted";

    /// <summary>An unexpected gateway failure.</summary>
    public const string InternalError = "internal_error";
}
