namespace LlmGateway.Pipeline.Errors;

/// <summary>
/// The published error contract (ADR-0014 decision 4, ADR-0017 decision 2): every reason belongs to exactly one of the
/// four classes the MCP gateway uses, so clients and dashboards act on the class without knowing every reason.
/// </summary>
public static class LlmReasonClasses
{
    /// <summary>Identity, lifecycle, allowlist or enforcement: the caller may not do this.</summary>
    public const string Authorization = "authorization";

    /// <summary>The request or its content is not acceptable.</summary>
    public const string Validation = "validation";

    /// <summary>A provider or a dependency failed.</summary>
    public const string Upstream = "upstream";

    /// <summary>A ceiling, limit or budget was reached.</summary>
    public const string RateLimit = "rate_limit";

    /// <summary>Outcome class of an allowed call.</summary>
    public const string Ok = "ok";

    /// <summary>Outcome class of an unexpected gateway failure.</summary>
    public const string Internal = "internal";

    private static readonly IReadOnlyDictionary<string, string> Classes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LlmReasons.CredentialMissing] = Authorization,
        [LlmReasons.CredentialInvalid] = Authorization,
        [LlmReasons.TokenInvalid] = Authorization,
        [LlmReasons.TokenClaimsSensitive] = Authorization,
        [LlmReasons.WorkloadIdentityRequired] = Authorization,
        [LlmReasons.AssuranceInsufficient] = Authorization,
        [LlmReasons.PersonaProviderMismatch] = Authorization,
        [LlmReasons.SessionLimitExceeded] = Authorization,
        [LlmReasons.AgentNotRegistered] = Authorization,
        [LlmReasons.EnvironmentMismatch] = Authorization,
        [LlmReasons.AgentNotActive] = Authorization,
        [LlmReasons.IdentityNotActive] = Authorization,
        [LlmReasons.AgentDenied] = Authorization,
        [LlmReasons.AgentSuspended] = Authorization,
        [LlmReasons.DenyAll] = Authorization,
        [LlmReasons.ModelNotAllowed] = Authorization,
        [LlmReasons.SystemPersonaNotGranted] = Authorization,
        [Platform.Identity.IdentityReasons.IssuerNotTrusted] = Authorization,
        [Platform.Identity.IdentityReasons.TokenReplayed] = Authorization,
        [Platform.Identity.IdentityReasons.PersonaUnknown] = Authorization,
        [Platform.Identity.IdentityReasons.ScopeInsufficient] = Authorization,
        [LlmReasons.RequestInvalid] = Validation,
        [LlmReasons.RequestTooLarge] = Validation,
        [LlmReasons.FeatureRefused] = Validation,
        [LlmReasons.ModalityRefused] = Validation,
        [LlmReasons.ModelUnbound] = Validation,
        [LlmReasons.OutputLimitExceeded] = Validation,
        [LlmReasons.PromptBlocked] = Validation,
        [LlmReasons.CompletionBlocked] = Validation,
        [LlmReasons.ContentUnsafe] = Validation,
        [LlmReasons.DataClassMismatch] = Validation,
        [LlmReasons.RegulatedDataOutsideProduction] = Validation,
        [LlmReasons.RegulatedDataWithoutSubject] = Validation,
        [LlmReasons.BudgetCurrencyUnpriced] = Validation,
        [LlmReasons.ClientAborted] = Validation,
        [LlmReasons.RateLimited] = RateLimit,
        [LlmReasons.BudgetExhausted] = RateLimit,
        [LlmReasons.CredentialUnavailable] = Upstream,
        [LlmReasons.AuditUnavailable] = Upstream,
        [LlmReasons.PolicyUnavailable] = Upstream,
        [LlmReasons.BudgetUnavailable] = Upstream,
        [LlmReasons.UpstreamUnavailable] = Upstream,
        [LlmReasons.UpstreamError] = Upstream,
        [LlmReasons.UpstreamTimeout] = Upstream,
        [Platform.Identity.IdentityReasons.IssuerMetadataUnavailable] = Upstream,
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
