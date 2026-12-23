using Registry.Domain.Agents;

namespace Registry.Infrastructure.Reconciliation;

/// <summary>An agent as the registry knows it.</summary>
/// <param name="Id">Agent id.</param>
/// <param name="ExternalKey">External key.</param>
/// <param name="State">Lifecycle state.</param>
/// <param name="Principals">Identity principals across environments.</param>
/// <param name="Identities">Per-environment identities with the tags their directory principals must carry (HI-03); <c>null</c> to skip tag checks.</param>
public sealed record AgentSnapshot(Guid Id, string ExternalKey, LifecycleState State, IReadOnlyList<string> Principals, IReadOnlyList<IdentitySnapshot>? Identities = null);

/// <summary>One environment's identity and the tags its directory principal must carry.</summary>
/// <param name="Environment">Environment (lower case).</param>
/// <param name="PrincipalId">Directory principal.</param>
/// <param name="ExpectedTags">Governance tags (<c>{prefix}registry-id</c>, environment, class, sponsor) and boundary tags.</param>
/// <param name="Active">Whether the identity is active (only active identities are suspended on a conflict).</param>
public sealed record IdentitySnapshot(string Environment, string PrincipalId, IReadOnlyList<string> ExpectedTags, bool Active);

/// <summary>A workload principal as the directory (Entra ID) knows it.</summary>
/// <param name="Id">Object id.</param>
/// <param name="AppId">Application (client) id.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Enabled">Whether sign-in is enabled.</param>
/// <param name="Tags">Directory tags, or <c>null</c> when the source does not read them.</param>
public sealed record DirectoryPrincipal(string Id, string? AppId, string DisplayName, bool Enabled, IReadOnlyList<string>? Tags = null);

/// <summary>An enforcement action as a gateway, or the registry's mirror, holds it.</summary>
/// <param name="Source">Gateway name, or <c>registry-mirror</c>.</param>
/// <param name="AgentId">Agent, or <c>null</c> for the global deny-all switch.</param>
/// <param name="Level">Level (lower case).</param>
/// <param name="ExpiresAt">Expiry, if any.</param>
public sealed record EnforcementEntry(string Source, Guid? AgentId, string Level, DateTimeOffset? ExpiresAt);

/// <summary>One discrepancy found by reconciliation.</summary>
/// <param name="Kind">Drift kind (see <see cref="Reconciler"/>).</param>
/// <param name="Subject">What it concerns (agent key, principal id, gateway/agent).</param>
/// <param name="Detail">Explanation (no secrets).</param>
/// <param name="AgentId">Agent the drift concerns, when it is a registered agent's identity.</param>
/// <param name="Environment">Environment of that identity.</param>
/// <param name="Action">What reconciliation did about it (<c>identity-suspended</c>, or <c>audit:identity-suspended</c> in audit mode).</param>
public sealed record Drift(string Kind, string Subject, string Detail, Guid? AgentId = null, string? Environment = null, string? Action = null);

/// <summary>
/// Compares the registry with the directory and the gateways (RG-I03, directory-reconciliation) and reports drift. Pure logic: the sources
/// are read through APIs by <see cref="ReconciliationService"/>.
/// <list type="bullet">
/// <item><c>unregistered-principal</c>: tagged as an agent in Entra, unknown to the registry (shadow agent).</item>
/// <item><c>missing-principal</c>: a registry agent's principal does not exist in Entra.</item>
/// <item><c>disabled-principal</c>: an active agent's principal is disabled in Entra.</item>
/// <item><c>retired-principal-enabled</c>: a retired agent's principal can still sign in.</item>
/// <item><c>untagged-principal</c>: an identity's principal lacks a governance or boundary tag (HI-03).</item>
/// <item><c>boundary-mismatch</c>: an identity's principal carries a tag that contradicts the registry (another
/// registry id, environment, class, sponsor or boundary): the principal was changed outside governance, so the
/// identity is suspended.</item>
/// <item><c>enforcement-unknown-agent</c>: a gateway enforces an action for an agent the registry does not have.</item>
/// <item><c>enforcement-mismatch</c>: a gateway's enforcement state differs from the registry's audited mirror.</item>
/// </list>
/// </summary>
public static class Reconciler
{
    /// <summary>Source name of the registry's enforcement mirror.</summary>
    public const string Mirror = "registry-mirror";

    /// <summary>
    /// Finds drift.
    /// </summary>
    /// <param name="agents">Registry agents.</param>
    /// <param name="directory">Directory principals tagged as agents, or <c>null</c> when the directory was not checked.</param>
    /// <param name="enforcement">Enforcement entries from each gateway and the registry mirror.</param>
    /// <param name="gateways">Gateways that were read.</param>
    /// <param name="now">Evaluation time (expired actions count as normal).</param>
    /// <param name="resources">Agent identities read as cloud resources, or <c>null</c> when they were not checked.</param>
    /// <param name="rules">How cloud-resource identities are judged.</param>
    /// <returns>Drift, ordered by kind and subject.</returns>
    public static IReadOnlyList<Drift> Compare(
        IReadOnlyList<AgentSnapshot> agents,
        IReadOnlyList<DirectoryPrincipal>? directory,
        IReadOnlyList<EnforcementEntry> enforcement,
        IReadOnlyList<string> gateways,
        DateTimeOffset now,
        IReadOnlyList<ResourceIdentity>? resources = null,
        ResourceRules? rules = null)
    {
        var drifts = new List<Drift>();
        if (directory is not null) drifts.AddRange(CompareDirectory(agents, directory));
        if (resources is not null) drifts.AddRange(CompareResources(agents, resources, rules ?? new ResourceRules()));
        drifts.AddRange(CompareEnforcement(agents, enforcement, gateways, now));
        return drifts.OrderBy(d => d.Kind, StringComparer.Ordinal).ThenBy(d => d.Subject, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Registry agents against directory principals (matched by object id or app id).
    /// </summary>
    private static IEnumerable<Drift> CompareDirectory(IReadOnlyList<AgentSnapshot> agents, IReadOnlyList<DirectoryPrincipal> directory)
    {
        var lookup = new Dictionary<string, DirectoryPrincipal>(StringComparer.OrdinalIgnoreCase);
        foreach (var principal in directory)
        {
            lookup[principal.Id] = principal;
            if (principal.AppId is { Length: > 0 } appId) lookup[appId] = principal;
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in agents)
        {
            foreach (var principalId in agent.Principals)
            {
                if (!lookup.TryGetValue(principalId, out var principal))
                {
                    if (agent.State != LifecycleState.Retired)
                    {
                        yield return new Drift("missing-principal", agent.ExternalKey, $"Principal {principalId} is not in the directory.");
                    }

                    continue;
                }

                used.Add(principal.Id);
                if (agent.Identities?.FirstOrDefault(i => string.Equals(i.PrincipalId, principalId, StringComparison.OrdinalIgnoreCase)) is { } identity && principal.Tags is { } tags)
                {
                    foreach (var drift in CompareTags(agent, identity, tags)) yield return drift;
                }

                if (agent.State == LifecycleState.Active && !principal.Enabled)
                {
                    yield return new Drift("disabled-principal", agent.ExternalKey, $"Principal {principal.Id} is disabled but the agent is active.");
                }
                else if (agent.State == LifecycleState.Retired && principal.Enabled)
                {
                    yield return new Drift("retired-principal-enabled", agent.ExternalKey, $"Principal {principal.Id} can still sign in although the agent is retired.");
                }
            }
        }

        foreach (var principal in directory.Where(p => !used.Contains(p.Id)))
        {
            yield return new Drift("unregistered-principal", principal.Id, $"'{principal.DisplayName}' is tagged as an agent in the directory but is not registered.");
        }
    }

    /// <summary>
    /// An identity's expected tags against its principal's: a <c>key:value</c> tag conflicts when the principal has the
    /// key with another value, and is missing when the principal lacks it. Retired agents are not checked.
    /// </summary>
    private static IEnumerable<Drift> CompareTags(AgentSnapshot agent, IdentitySnapshot identity, IReadOnlyList<string> tags)
    {
        if (agent.State == LifecycleState.Retired) yield break;

        var present = tags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byKey = tags.Where(t => t.Contains(':')).GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<string>();
        var missing = new List<string>();
        foreach (var expected in identity.ExpectedTags.Where(t => !present.Contains(t)))
        {
            if (expected.Contains(':') && byKey.TryGetValue(Key(expected), out var others)) conflicts.Add($"{expected} (directory has {string.Join(", ", others)})");
            else missing.Add(expected);
        }

        if (conflicts.Count > 0)
        {
            yield return new Drift("boundary-mismatch", agent.ExternalKey, $"Principal {identity.PrincipalId} ({identity.Environment}) contradicts the registry: {string.Join("; ", conflicts)}.", agent.Id, identity.Environment);
        }

        if (missing.Count > 0)
        {
            yield return new Drift("untagged-principal", agent.ExternalKey, $"Principal {identity.PrincipalId} ({identity.Environment}) lacks tags: {string.Join(", ", missing)}.", agent.Id, identity.Environment);
        }
    }

    /// <summary>
    /// The key of a <c>key:value</c> tag.
    /// </summary>
    /// <summary>
    /// Compares the agent identities that exist as cloud resources with the registry (HI-03, ID-03): each must sit in
    /// the boundary resource group of its registered environment, carry a template tag, and carry the registry's
    /// governance tags; one the registry does not know is drift.
    /// </summary>
    private static IEnumerable<Drift> CompareResources(IReadOnlyList<AgentSnapshot> agents, IReadOnlyList<ResourceIdentity> resources, ResourceRules rules)
    {
        var registered = new Dictionary<string, (AgentSnapshot Agent, IdentitySnapshot Identity)>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in agents)
        {
            foreach (var identity in agent.Identities ?? []) registered[identity.PrincipalId] = (agent, identity);
        }

        foreach (var resource in resources)
        {
            var match = registered.TryGetValue(resource.PrincipalId, out var found) ? found : ((AgentSnapshot Agent, IdentitySnapshot Identity)?)null;
            var inBoundary = resource.ResourceGroup.StartsWith(rules.BoundaryPrefix, StringComparison.OrdinalIgnoreCase);
            if (!inBoundary)
            {
                yield return new Drift(
                    "identity-outside-boundary", resource.Name, $"Agent identity {resource.Name} is in resource group {resource.ResourceGroup}, outside the agent identity boundary.",
                    match?.Agent.Id, match?.Identity.Environment);
            }

            if (!resource.Tags.ContainsKey($"{rules.TagPrefix}template"))
            {
                yield return new Drift("untemplated-identity", resource.Name, $"Agent identity {resource.Name} carries no template tag, so it was not created from an approved template.", match?.Agent.Id);
            }

            if (match is not { } known)
            {
                yield return new Drift("unregistered-identity", resource.Name, $"Agent identity {resource.Name} ({resource.PrincipalId}) is not registered.");
                continue;
            }

            if (inBoundary && !string.Equals(resource.ResourceGroup[rules.BoundaryPrefix.Length..], known.Identity.Environment, StringComparison.OrdinalIgnoreCase))
            {
                yield return new Drift(
                    "boundary-mismatch", known.Agent.ExternalKey,
                    $"Identity {resource.Name} is in {resource.ResourceGroup} but registered for {known.Identity.Environment}.", known.Agent.Id, known.Identity.Environment);
            }

            var governance = known.Identity with { ExpectedTags = [.. known.Identity.ExpectedTags.Where(t => t.StartsWith(rules.TagPrefix, StringComparison.OrdinalIgnoreCase))] };
            foreach (var drift in CompareTags(known.Agent, governance, [.. resource.Tags.Select(t => $"{t.Key}:{t.Value}")])) yield return drift;
        }
    }

    private static string Key(string tag) => tag[..tag.IndexOf(':')];

    /// <summary>
    /// Each gateway's enforcement state against the registry's audited mirror.
    /// </summary>
    private static IEnumerable<Drift> CompareEnforcement(IReadOnlyList<AgentSnapshot> agents, IReadOnlyList<EnforcementEntry> enforcement, IReadOnlyList<string> gateways, DateTimeOffset now)
    {
        var known = agents.Select(a => a.Id).ToHashSet();
        var effective = enforcement.Where(e => e.ExpiresAt is null || e.ExpiresAt > now).ToList();
        var mirror = effective.Where(e => e.Source == Mirror).ToDictionary(e => e.AgentId ?? Guid.Empty, e => e.Level);

        foreach (var gateway in gateways)
        {
            var state = effective.Where(e => e.Source == gateway).ToDictionary(e => e.AgentId ?? Guid.Empty, e => e.Level);
            foreach (var (agentId, level) in state.Where(s => s.Key != Guid.Empty && !known.Contains(s.Key)))
            {
                yield return new Drift("enforcement-unknown-agent", $"{gateway}/{agentId}", $"The gateway enforces '{level}' for an agent the registry does not have.");
            }

            foreach (var agentId in state.Keys.Union(mirror.Keys))
            {
                var gatewayLevel = Normalize(state.GetValueOrDefault(agentId));
                var mirroredLevel = Normalize(mirror.GetValueOrDefault(agentId));
                if (gatewayLevel != mirroredLevel)
                {
                    var subject = agentId == Guid.Empty ? "deny-all" : agentId.ToString();
                    yield return new Drift("enforcement-mismatch", $"{gateway}/{subject}", $"The gateway has '{gatewayLevel}', the registry's audited record has '{mirroredLevel}'.");
                }
            }
        }
    }

    /// <summary>
    /// Treats a missing action as normal.
    /// </summary>
    private static string Normalize(string? level) => string.IsNullOrEmpty(level) ? "normal" : level.ToLowerInvariant();
}

/// <summary>
/// How cloud-resource identities are judged.
/// </summary>
/// <param name="TagPrefix">Prefix of the governance tags.</param>
/// <param name="BoundaryPrefix">Prefix of the agent identity resource groups.</param>
public sealed record ResourceRules(string TagPrefix = "mcp-", string BoundaryPrefix = "rg-agent-identities-");

/// <summary>A reconciliation report.</summary>
/// <param name="RunId">Run id.</param>
/// <param name="RunAt">Run time.</param>
/// <param name="Sources">Sources read.</param>
/// <param name="Drifts">Drift found.</param>
public sealed record ReconciliationReport(Guid RunId, DateTimeOffset RunAt, IReadOnlyList<string> Sources, IReadOnlyList<Drift> Drifts);
