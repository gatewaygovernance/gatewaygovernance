namespace Gateway.Core.Errors;

/// <summary>
/// The published error contract (MS-F06, ADR-0014 decision 4): every reason in <see cref="GatewayReasons"/> belongs to
/// exactly one of four classes, so clients and dashboards can act on the class without knowing every reason.
/// </summary>
public static class GatewayReasonClasses
{
    /// <summary>Identity, grant, lifecycle or enforcement: the caller may not do this.</summary>
    public const string Authorization = "authorization";

    /// <summary>The request, its schema, headers or content is not acceptable.</summary>
    public const string Validation = "validation";

    /// <summary>A backend or a dependency (credentials, manifests, audit) failed.</summary>
    public const string Upstream = "upstream";

    /// <summary>A ceiling or limit was reached.</summary>
    public const string RateLimit = "rate_limit";

    /// <summary>Outcome class of an allowed call.</summary>
    public const string Ok = "ok";

    /// <summary>Outcome class of an unexpected gateway failure.</summary>
    public const string Internal = "internal";

    private static readonly IReadOnlyDictionary<string, string> Classes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [GatewayReasons.ActorTokenMissing] = Authorization,
        [GatewayReasons.SubjectTokenMissing] = Authorization,
        [GatewayReasons.TokenInvalid] = Authorization,
        [GatewayReasons.IssuerNotTrusted] = Authorization,
        [GatewayReasons.TokenReplayed] = Authorization,
        [GatewayReasons.PersonaUnknown] = Authorization,
        [GatewayReasons.ScopeInsufficient] = Authorization,
        [GatewayReasons.TokenClaimsSensitive] = Authorization,
        [GatewayReasons.AssuranceInsufficient] = Authorization,
        [GatewayReasons.PersonaProviderMismatch] = Authorization,
        [GatewayReasons.SessionLimitExceeded] = Authorization,
        [GatewayReasons.HumanApprovalRequired] = Authorization,
        [GatewayReasons.SessionUnknown] = Authorization,
        [GatewayReasons.SessionMismatch] = Authorization,
        [GatewayReasons.SessionRequired] = Authorization,
        [GatewayReasons.AgentNotRegistered] = Authorization,
        [GatewayReasons.EnvironmentMismatch] = Authorization,
        [GatewayReasons.AgentNotActive] = Authorization,
        [GatewayReasons.IdentityNotActive] = Authorization,
        [GatewayReasons.NotGranted] = Authorization,
        [GatewayReasons.ResourceScopeViolation] = Authorization,
        [GatewayReasons.PolicyUnavailable] = Authorization,
        [GatewayReasons.AgentDenied] = Authorization,
        [GatewayReasons.DenyAll] = Authorization,
        [GatewayReasons.AgentSuspended] = Authorization,
        [GatewayReasons.OriginNotAllowed] = Authorization,
        [GatewayReasons.RequestStateInvalid] = Authorization,
        [GatewayReasons.ProtocolVersionUnsupported] = Validation,
        [GatewayReasons.MethodUnknown] = Validation,
        [GatewayReasons.ToolUnknown] = Validation,
        [GatewayReasons.PromptUnknown] = Validation,
        [GatewayReasons.ResourceUnknown] = Validation,
        [GatewayReasons.SchemaViolation] = Validation,
        [GatewayReasons.InspectionBlocked] = Validation,
        [GatewayReasons.InspectionUnavailable] = Validation,
        [GatewayReasons.HeaderMismatch] = Validation,
        [GatewayReasons.RequestMetadataInvalid] = Validation,
        [GatewayReasons.InputRequestRefused] = Validation,
        [GatewayReasons.InputRequired] = Validation,
        [GatewayReasons.ClientAborted] = Validation,
        [GatewayReasons.IssuerMetadataUnavailable] = Upstream,
        [GatewayReasons.CredentialExchangeFailed] = Upstream,
        [GatewayReasons.CredentialInjectionFailed] = Upstream,
        [GatewayReasons.BackendUnavailable] = Upstream,
        [GatewayReasons.UpstreamBoundExceeded] = Upstream,
        [GatewayReasons.ManifestMismatch] = Upstream,
        [GatewayReasons.AuditUnavailable] = Upstream,
        ["backend_error"] = Upstream,
        [GatewayReasons.RateLimited] = RateLimit,
        [GatewayReasons.SubscriptionLimit] = RateLimit,
    };

    /// <summary>
    /// Returns a reason's class.
    /// </summary>
    /// <param name="reason">Reason, as in <c>error.data.reason</c>.</param>
    /// <returns>One of the four classes, or <see cref="Internal"/> for an unknown reason.</returns>
    public static string ClassOf(string? reason) => reason is not null && Classes.TryGetValue(reason, out var value) ? value : Internal;

    /// <summary>
    /// Returns the outcome class of an audited call.
    /// </summary>
    /// <param name="allowed">Whether the call was allowed.</param>
    /// <param name="reason">Refusal or error reason.</param>
    /// <returns><see cref="Ok"/> for an allowed call, else the reason's class.</returns>
    public static string OutcomeOf(bool allowed, string? reason) => allowed ? Ok : ClassOf(reason);

    /// <summary>
    /// Returns whether a reason is mapped (for the contract test).
    /// </summary>
    /// <param name="reason">Reason.</param>
    /// <returns><c>true</c> when mapped.</returns>
    public static bool IsMapped(string reason) => Classes.ContainsKey(reason);
}
