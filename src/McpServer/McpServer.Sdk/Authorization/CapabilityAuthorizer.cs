using McpServer.Sdk.Errors;
using McpServer.Sdk.Governance;
using McpServer.Sdk.Identity;
using McpServer.Sdk.Pipeline;
using Microsoft.Extensions.Options;
using Platform.Identity;
using Platform.Identity.Providers;
using Platform.Policy;
using Platform.Policy.Client;
using Platform.State.Enforcement;
using Platform.State.RateLimiting;

namespace McpServer.Sdk.Authorization;

/// <summary>
/// Authorizes each tool call, prompt and resource read on both halves of the dual token (MS-02): the agent
/// (registered, from the provider that vouches for it, active, in this environment, not suspended or denied) and the person's persona, which must hold a live
/// grant of that kind for the capability in the agent's access contract. The token must carry the capability's scope,
/// the running definition must match the one pinned in the catalog, and the capability's own rate limit applies (MS-08,
/// MS-10, ADR-0010). The contract is read from the registry by the connector itself, so no decision depends on the
/// gateway having made it first. It also decides re-identification (GR-07).
/// </summary>
/// <param name="options">Connector options.</param>
/// <param name="policies">Access contracts (cached registry policy).</param>
/// <param name="enforcement">Enforcement actions (EP-01 next-call deny).</param>
/// <param name="limiter">Rate limiter.</param>
/// <param name="clock">Time source.</param>
/// <param name="providers">Trusted identity providers (for the provider binding).</param>
public sealed class CapabilityAuthorizer(
    IOptions<ConnectorOptions> options,
    IPolicyProvider policies,
    IEnforcementStore enforcement,
    IRateLimiter limiter,
    TimeProvider clock,
    IdentityProviderRegistry providers)
{
    /// <summary>Lifecycle and identity state of agents allowed to act.</summary>
    public const string ActiveState = "active";

    private readonly ConnectorOptions _options = options.Value;

    /// <summary>
    /// Authorizes a call.
    /// </summary>
    /// <param name="caller">Agent and person.</param>
    /// <param name="capability">Governed tool, prompt or resource.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The authorized call.</returns>
    /// <exception cref="McpServerDenial">When any check fails.</exception>
    public async Task<McpCall> AuthorizeAsync(McpCaller caller, IGovernedCapability capability, CancellationToken cancellationToken)
    {
        var policy = await AgentAsync(caller, cancellationToken);
        var entry = Check(caller, capability, policy) is { } refusal ? throw refusal : CatalogEntry(policy, capability)!;

        var key = capability.Kind == CapabilityKinds.Tool
            ? $"mcp-server:{_options.Key}:{policy.AgentId:N}:{capability.Name}"
            : $"mcp-server:{_options.Key}:{policy.AgentId:N}:{capability.Kind}:{capability.Name}";
        var decision = await limiter.TryAcquireAsync(key, capability.CallsPerMinute);
        if (!decision.Allowed)
        {
            throw new McpServerDenial(429, McpServerDenial.RateLimitedCode, McpServerReasons.RateLimited, $"The rate limit of '{capability.Name}' is exhausted.", decision.RetryAfter);
        }

        return new McpCall(caller, capability, policy, entry, AudienceOf(policy, caller.Persona), MayReidentify(caller));
    }

    /// <summary>
    /// Returns the capabilities the caller could use (for the list methods): a token without a capability's scope, or a
    /// persona without its grant, does not see it.
    /// </summary>
    /// <param name="caller">Agent and person.</param>
    /// <param name="capabilities">Governed capabilities of one kind.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Names the caller may use.</returns>
    /// <exception cref="McpServerDenial">When the agent itself is refused.</exception>
    public async Task<IReadOnlySet<string>> VisibleAsync(McpCaller caller, IEnumerable<IGovernedCapability> capabilities, CancellationToken cancellationToken)
    {
        var policy = await AgentAsync(caller, cancellationToken);
        return capabilities.Where(c => Check(caller, c, policy) is null).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether the caller may receive identifiers (GR-07): only with the connector's PHI-class re-identification scope.
    /// The persona's grant, which acknowledges every data class the tool declares, identifiers' classes included, is
    /// the contract half; without the scope, results are de-identified.
    /// </summary>
    /// <param name="caller">Agent and person.</param>
    /// <returns><c>true</c> when identifiers may leave the connector.</returns>
    public bool MayReidentify(McpCaller caller) =>
        _options.ReidentificationScope is { Length: > 0 } scope && caller.Scopes.Contains(scope);

    /// <summary>
    /// Resolves the agent's policy and refuses an agent that may not act.
    /// </summary>
    private async Task<EffectivePolicyDto> AgentAsync(McpCaller caller, CancellationToken cancellationToken)
    {
        EffectivePolicyDto? policy;
        try
        {
            policy = await policies.GetAsync(caller.AgentPrincipal, cancellationToken);
        }
        catch (PolicyUnavailableException)
        {
            throw McpServerDenial.Unavailable(McpServerReasons.PolicyUnavailable, "The access contract is unavailable.");
        }

        if (policy is null || !VouchedFor(caller, policy)) throw McpServerDenial.Forbidden(McpServerReasons.AgentNotRegistered, "The agent identity is not registered.");
        if (!string.Equals(policy.Environment, _options.Environment, StringComparison.OrdinalIgnoreCase))
        {
            throw McpServerDenial.Forbidden(McpServerReasons.EnvironmentMismatch, "The agent identity is registered for a different environment.");
        }

        if (policy.LifecycleState != ActiveState) throw McpServerDenial.Forbidden(McpServerReasons.AgentNotActive, "The agent is not active.");
        if (policy.IdentityState is { } state && state != ActiveState) throw McpServerDenial.Forbidden(McpServerReasons.IdentityNotActive, $"The agent's identity is {state}.");

        var action = await enforcement.GetEffectiveAsync(policy.AgentId, cancellationToken);
        if (action is { Level: >= EnforcementLevel.Suspended } && action.IsInForce(clock.GetUtcNow()))
        {
            throw McpServerDenial.Forbidden(McpServerReasons.AgentDenied, "The agent is suspended or denied.");
        }

        return policy;
    }

    /// <summary>
    /// Whether the policy belongs to the caller (ADR-0012): under token exchange the gateway bound the principal to its
    /// provider before vouching for it; a validated agent token must come from the principal's own provider.
    /// </summary>
    private bool VouchedFor(McpCaller caller, EffectivePolicyDto policy) =>
        _options.Forwarding == CredentialForwardingNames.TokenExchange || AgentProviderBinding.Binds(policy, caller.AgentProvider, providers);

    /// <summary>
    /// Checks the capability against the catalog, the person's grant and the token's scopes; returns the refusal, if any.
    /// </summary>
    private McpServerDenial? Check(McpCaller caller, IGovernedCapability capability, EffectivePolicyDto policy)
    {
        var entry = CatalogEntry(policy, capability);
        if (entry is null || !entry.Attested)
        {
            return McpServerDenial.Forbidden(McpServerReasons.NotGranted, $"No attested {capability.Kind} '{capability.Name}' on '{_options.Key}' is in the agent's access contract.");
        }

        if (!string.Equals(entry.ManifestHash, capability.ManifestHash, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(entry.RequiredScope, capability.RequiredScope, StringComparison.Ordinal))
        {
            return McpServerDenial.Unavailable(McpServerReasons.ManifestMismatch, $"'{capability.Name}' differs from its registered definition; re-register the server.");
        }

        var now = clock.GetUtcNow();
        var granted = policy.Grants.Any(g =>
            g.Kind == capability.Kind && g.ServerKey == _options.Key && g.ToolName == capability.Name
            && string.Equals(g.Persona, caller.Persona, StringComparison.Ordinal) && (g.ExpiresAt is null || g.ExpiresAt > now));
        if (!granted) return McpServerDenial.Forbidden(McpServerReasons.NotGranted, $"The persona holds no grant for '{capability.Name}'.");

        return caller.Scopes.Contains(capability.RequiredScope)
            ? null
            : McpServerDenial.Forbidden(McpServerReasons.ScopeInsufficient, $"The token lacks the scope '{capability.RequiredScope}'.");
    }

    /// <summary>
    /// Finds this server's catalog entry for a capability in the policy.
    /// </summary>
    private ICatalogCapabilityDto? CatalogEntry(EffectivePolicyDto policy, IGovernedCapability capability)
    {
        var server = policy.Servers.FirstOrDefault(s => s.Key == _options.Key);
        if (server is null) return null;
        return capability.Kind switch
        {
            CapabilityKinds.Tool => server.Tools.FirstOrDefault(t => t.Name == capability.Name),
            CapabilityKinds.Prompt => server.PromptList.FirstOrDefault(p => p.Name == capability.Name),
            CapabilityKinds.Resource => server.ResourceList.FirstOrDefault(r => r.Name == capability.Name),
            _ => null,
        };
    }

    /// <summary>
    /// The persona's audience; a persona the policy does not describe is treated as external, the stricter audience.
    /// </summary>
    private static string AudienceOf(EffectivePolicyDto policy, string persona) =>
        policy.Personas?.FirstOrDefault(p => p.Id == persona)?.Audience ?? PolicyPersonaDto.External;
}
