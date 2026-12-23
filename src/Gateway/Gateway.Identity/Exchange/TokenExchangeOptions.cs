namespace Gateway.Identity.Exchange;

/// <summary>
/// The <c>token-exchange</c> forwarding strategy (ADR-0002), bound from <c>TokenExchange</c>. One exchange client per
/// subject identity provider; a subject from a provider without a client cannot be forwarded to an exchange server
/// (fail closed).
/// </summary>
public sealed class TokenExchangeOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "TokenExchange";

    /// <summary>Exchange clients by subject provider.</summary>
    public List<TokenExchangeClientOptions> Clients { get; set; } = [];

    /// <summary>Upper bound on how long an exchanged token is reused (zero disables caching).</summary>
    public TimeSpan MaxCacheTtl { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Margin before the exchanged token's expiry at which it is no longer reused.</summary>
    public TimeSpan ExpirySkew { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum cached tokens per replica.</summary>
    public int MaxCacheEntries { get; set; } = 10_000;

    /// <summary>
    /// Header carrying the validated agent principal to the backend (over mTLS only), because neither Keycloak standard
    /// token exchange nor Entra on-behalf-of issues an <c>act</c> claim for a separate workload identity.
    /// </summary>
    public string ActorHeader { get; set; } = "X-Agent-Principal";

    /// <summary>
    /// Validates every client.
    /// </summary>
    /// <exception cref="InvalidOperationException">On incomplete or insecure settings.</exception>
    public void Validate()
    {
        if (MaxCacheTtl < TimeSpan.Zero || MaxCacheTtl > TimeSpan.FromMinutes(5)) throw new InvalidOperationException("TokenExchange:MaxCacheTtl must be between 0 and 5 minutes.");
        var duplicate = Clients.GroupBy(c => c.SubjectProviderId, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"Subject provider '{duplicate.Key}' has more than one token exchange client.");
        foreach (var client in Clients) client.Validate();
    }
}

/// <summary>
/// One exchange client: how the gateway authenticates to a subject IdP's token endpoint.
/// </summary>
public sealed class TokenExchangeClientOptions
{
    /// <summary>Subject identity provider id (from <c>IdentityProviders</c>) whose tokens this client exchanges.</summary>
    public string SubjectProviderId { get; set; } = string.Empty;

    /// <summary>Exchange protocol: <c>rfc8693</c> (Keycloak standard token exchange, generic) or <c>entra-obo</c>.</summary>
    public string Type { get; set; } = TokenExchangeTypes.Rfc8693;

    /// <summary>Token endpoint URL.</summary>
    public string TokenEndpoint { get; set; } = string.Empty;

    /// <summary>The gateway's client id at the IdP.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Client secret (from Key Vault). Prefer <see cref="ClientAssertionFile"/> in Azure.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>File holding a federated client assertion (e.g. <c>AZURE_FEDERATED_TOKEN_FILE</c> for workload identity); re-read on every exchange.</summary>
    public string? ClientAssertionFile { get; set; }

    /// <summary>Send the agent token as RFC 8693 <c>actor_token</c> (only for IdPs that support delegation).</summary>
    public bool SendActorToken { get; set; }

    /// <summary>Exchange request timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Require an HTTPS token endpoint (only disable for local development).</summary>
    public bool RequireHttps { get; set; } = true;

    /// <summary>
    /// Validates the client.
    /// </summary>
    /// <exception cref="InvalidOperationException">On incomplete or insecure settings.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SubjectProviderId)) throw Invalid("requires SubjectProviderId");
        if (!TokenExchangeTypes.All.Contains(Type)) throw Invalid($"has unsupported type '{Type}'");
        if (string.IsNullOrWhiteSpace(ClientId)) throw Invalid("requires ClientId");
        if (!Uri.TryCreate(TokenEndpoint, UriKind.Absolute, out var endpoint)) throw Invalid("requires an absolute TokenEndpoint");
        if (RequireHttps && endpoint.Scheme != Uri.UriSchemeHttps) throw Invalid("requires an HTTPS TokenEndpoint");
        if (string.IsNullOrEmpty(ClientSecret) == string.IsNullOrEmpty(ClientAssertionFile)) throw Invalid("requires exactly one of ClientSecret or ClientAssertionFile");
    }

    /// <summary>
    /// Creates a configuration error naming this client.
    /// </summary>
    private InvalidOperationException Invalid(string problem) => new($"Token exchange client for '{SubjectProviderId}' {problem}.");
}

/// <summary>
/// Supported exchange protocols.
/// </summary>
public static class TokenExchangeTypes
{
    /// <summary>RFC 8693 token exchange.</summary>
    public const string Rfc8693 = "rfc8693";

    /// <summary>Microsoft Entra on-behalf-of.</summary>
    public const string EntraOnBehalfOf = "entra-obo";

    /// <summary>All supported types.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Rfc8693, EntraOnBehalfOf };
}
