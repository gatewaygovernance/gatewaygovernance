using Platform.Identity.Assurance;

namespace Platform.Identity;

/// <summary>
/// One trusted identity provider, bound from the <c>IdentityProviders</c> configuration list (version-controlled YAML
/// or JSON, MG-F06). Adding an IdP is a configuration change, not a code change. Which settings apply depends on the
/// provider type; type-specific defaults (issuer, metadata URL, principal claim) are resolved by the type.
/// </summary>
public sealed class IdentityProviderOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "IdentityProviders";

    /// <summary>Claim-mapping key for the stable principal id.</summary>
    public const string PrincipalMapping = "principal";

    /// <summary>Claim-mapping key for the subject persona.</summary>
    public const string PersonaMapping = "persona";

    /// <summary>Claim-mapping key for the deployment environment the token is bound to.</summary>
    public const string EnvironmentMapping = "environment";

    /// <summary>Provider id, e.g. <c>entra-corporate</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Provider type: <c>entra</c>, <c>keycloak</c>, <c>oidc</c>, <c>active-directory</c>, <c>saml2</c> or a plugin type.</summary>
    public string Type { get; set; } = "oidc";

    /// <summary>Issuer (OIDC issuer, or SAML IdP entity id). Required for <c>oidc</c> and <c>saml2</c>; derived for others.</summary>
    public string? Issuer { get; set; }

    /// <summary>Additional accepted issuers (e.g. Entra v1 <c>https://sts.windows.net/{tenant}/</c>).</summary>
    public List<string> AdditionalIssuers { get; set; } = [];

    /// <summary>Metadata URL: OIDC discovery for JWT types, SAML metadata XML for <c>saml2</c>. Derived when omitted.</summary>
    public string? MetadataUrl { get; set; }

    /// <summary>Federation metadata XML (ADFS) used to validate SAML assertions; derived from <see cref="BaseUrl"/> when omitted.</summary>
    public string? FederationMetadataUrl { get; set; }

    /// <summary>SAML entity id for ADFS (defaults to <c>http://{host}/adfs/services/trust</c>).</summary>
    public string? SamlEntityId { get; set; }

    /// <summary>Entra tenant id.</summary>
    public string? TenantId { get; set; }

    /// <summary>Base URL (Keycloak server, or ADFS host).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Keycloak realm.</summary>
    public string? Realm { get; set; }

    /// <summary>Accepted audiences (at least one): JWT <c>aud</c> or SAML <c>AudienceRestriction</c>.</summary>
    public List<string> Audiences { get; set; } = [];

    /// <summary>Roles the provider is trusted for.</summary>
    public List<TokenRole> Roles { get; set; } = [];

    /// <summary>
    /// Claim mappings: <c>principal</c>, <c>persona</c> (alias <c>personaType</c>) and <c>environment</c> to the claim
    /// names this IdP uses, e.g. <c>persona: custom:persona</c>.
    /// </summary>
    public Dictionary<string, string> ClaimMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Optional translation of IdP persona values to persona ids from the active compliance profiles. When set, a persona
    /// value not listed is rejected (<c>persona_unknown</c>).
    /// </summary>
    public Dictionary<string, string> PersonaValues { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Require HTTPS metadata (only disable for local development).</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Accepted JWT signing algorithms. Symmetric (HS*) and <c>none</c> are never accepted.</summary>
    public List<string> AllowedAlgorithms { get; set; } = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];

    /// <summary>Allowed clock skew (at most five minutes).</summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Longest lifetime a token from this provider may have (ID-05): one hour by default, as federated and interactive
    /// credentials must be. Raise it only for a mechanism that issues longer tokens (managed identity tokens), and record
    /// the residual window and its owner in docs/operations/credential-lifetimes.md. At most 24 hours.
    /// </summary>
    public TimeSpan MaxTokenLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How often metadata and signing keys are refreshed.</summary>
    public TimeSpan MetadataRefreshInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Oldest metadata the provider may validate with. Past this age (refreshes failing), tokens from this issuer are
    /// rejected; other issuers are unaffected (fail closed per issuer).
    /// </summary>
    public TimeSpan MaxMetadataAge { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Replay protection; defaults per type (<c>BindToActor</c> for SAML, <c>None</c> for JWT).</summary>
    public ReplayProtection? ReplayProtection { get; set; }

    /// <summary>
    /// Scopes every token from this provider must carry, checked on every call (token-scopes). A token missing one is refused
    /// with <c>scope_insufficient</c>. Required unless token-scopes is off for the provider in the controls file.
    /// </summary>
    public List<string> RequiredScopes { get; set; } = [];

    /// <summary>
    /// Claims that carry scopes; values are split on whitespace. Empty means <see cref="DefaultScopeClaims"/>
    /// (<c>scp</c> and <c>scope</c> for delegated scopes, <c>roles</c> for application permissions).
    /// </summary>
    public List<string> ScopeClaims { get; set; } = [];

    /// <summary>
    /// Deprecated (ADR-0011): accepts tokens without a scope check. Set token-scopes <c>off</c> for the provider in the
    /// controls file instead, with <c>notApplicable</c> for issuers that cannot express scopes.
    /// </summary>
    public bool AllowUnscopedTokens { get; set; }

    /// <summary>How subject tokens prove assurance levels (persona-assurance); unmapped evidence counts as AAL1 and IAL1.</summary>
    public AssuranceOptions Assurance { get; set; } = new();

    /// <summary>Scope claims read when <see cref="ScopeClaims"/> is empty.</summary>
    public static IReadOnlyList<string> DefaultScopeClaims { get; } = ["scp", "scope", "roles"];

    /// <summary>The scope claims in effect.</summary>
    public IReadOnlyList<string> EffectiveScopeClaims => ScopeClaims.Count > 0 ? ScopeClaims : DefaultScopeClaims;

    /// <summary>
    /// Returns the claim configured for a mapping key, or the fallback.
    /// </summary>
    /// <param name="key">Mapping key (<see cref="PrincipalMapping"/>, <see cref="PersonaMapping"/>, <see cref="EnvironmentMapping"/>).</param>
    /// <param name="fallback">Claim used when not mapped.</param>
    /// <returns>The claim name, or <c>null</c> when neither is set.</returns>
    public string? MappedClaim(string key, string? fallback = null) =>
        ClaimMappings.TryGetValue(key, out var claim) ? claim
        : key == PersonaMapping && ClaimMappings.TryGetValue("personaType", out var alias) ? alias
        : fallback;

    /// <summary>
    /// Ensures the type-independent configuration is complete and secure.
    /// </summary>
    /// <exception cref="InvalidOperationException">On missing ids, audiences, roles or scopes, insecure algorithms or excessive skew.</exception>
    public void Validate()
    {
        Require(Id, nameof(Id));
        if (Audiences.Count == 0) throw Invalid("must declare at least one audience");
        if (Roles.Count == 0) throw Invalid("must declare at least one role");
        if (RequiredScopes.Any(string.IsNullOrWhiteSpace)) throw Invalid("may not declare a blank required scope");
        if (AllowedAlgorithms.Any(a => a.StartsWith("HS", StringComparison.OrdinalIgnoreCase) || a.Equals("none", StringComparison.OrdinalIgnoreCase)))
        {
            throw Invalid("may not allow symmetric or unsigned algorithms");
        }

        if (ClockSkew < TimeSpan.Zero || ClockSkew > TimeSpan.FromMinutes(5)) throw Invalid("clock skew must be between 0 and 5 minutes");
        if (MaxMetadataAge < MetadataRefreshInterval) throw Invalid("MaxMetadataAge must be at least MetadataRefreshInterval");
        if (MaxTokenLifetime < TimeSpan.FromMinutes(5) || MaxTokenLifetime > TimeSpan.FromHours(24)) throw Invalid("MaxTokenLifetime must be between 5 minutes and 24 hours (ID-05)");
        Assurance.Validate(Id);
    }

    /// <summary>
    /// Returns a required value or throws naming the missing setting.
    /// </summary>
    /// <param name="value">Value.</param>
    /// <param name="name">Setting name.</param>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidOperationException">When the value is missing.</exception>
    public string Require(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw Invalid($"requires {name}") : value;

    /// <summary>
    /// Creates a configuration error naming this provider.
    /// </summary>
    private InvalidOperationException Invalid(string problem) => new($"Identity provider '{Id}' {problem}.");
}
