using Microsoft.EntityFrameworkCore;
using Platform.Controls;
using Platform.Controls.Catalog;
using Platform.Controls.Model;
using Registry.Api.Controls;
using Registry.Api.Application.Catalog;
using Registry.Api.Mapping;
using Platform.Policy;
using Registry.Domain.Agents;
using Registry.Domain.BreakGlass;
using Registry.Domain.Catalog;
using Registry.Domain.Compliance;
using Registry.Domain.Contracts;
using Registry.Domain.Personas;
using Registry.Domain.Risk;
using Registry.Infrastructure.Compliance;
using Registry.Infrastructure.Persistence;

namespace Registry.Api.Application.Gateway;

/// <summary>
/// Resolves the effective policy for an identity principal: the owning agent, its enforceable contract and the routable
/// servers the grants reference. Default deny is built in: a non-active agent, a missing contract, a non-routable server
/// or a server failing its forwarding rule all produce no grant for the affected tools. A non-production identity never
/// receives a grant over regulated data (nonprod-data, in the mode the controls file sets for the agent), whatever the
/// contract or a break-glass grant says.
/// </summary>
/// <param name="db">Registry database context.</param>
/// <param name="catalog">Catalog lookup.</param>
/// <param name="compliance">Composed compliance rules.</param>
/// <param name="clock">Time source.</param>
/// <param name="controls">The registry's controls.</param>
/// <param name="logger">Logger.</param>
/// <param name="http">Current request, for the audit-mode response header.</param>
/// <param name="stack">Approved-stack and signing rules (ADR-0013): a server they refuse is not routed.</param>
public sealed class EffectivePolicyBuilder(
    RegistryDbContext db, CatalogLookup catalog, ComplianceContext compliance, TimeProvider clock, IControls controls, ILogger<EffectivePolicyBuilder> logger, IHttpContextAccessor http,
    StackConformanceControl stack)
{
    /// <summary>
    /// Builds the policy for the agent that owns <paramref name="principalId"/>.
    /// </summary>
    /// <param name="principalId">Identity principal from the agent's actor token.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The policy, or <c>null</c> when no registered agent, or more than one, owns the principal.</returns>
    public async Task<EffectivePolicyDto?> BuildForPrincipalAsync(string principalId, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().SingleByPrincipalAsync(principalId, cancellationToken);
        if (agent is null) return null;

        var now = clock.GetUtcNow();
        var identity = agent.Environments.First(e => e.IdentityPrincipalId == principalId);
        var environment = identity.EnvironmentType;
        var active = agent.LifecycleState == LifecycleState.Active && identity.State == IdentityState.Active;
        var contract = active ? await EnforceableContractAsync(agent.Id, now, cancellationToken) : null;
        var emergency = active ? await ActiveBreakGlassAsync(agent.Id, now, cancellationToken) : [];
        var tier = await TierAsync(agent, cancellationToken);
        var floors = compliance.FloorsForTier(tier);

        var grants = (contract?.Grants ?? []).Select(g => new PolicyGrantDto(g.Persona, g.ServerKey, g.ToolName, g.DataClasses, g.CallsPerMinute, Kind: CapabilityRules.Label(g.Kind), CaptureContent: g.CaptureContent))
            .Concat(emergency.SelectMany(b => b.Grants.Select(g => new PolicyGrantDto(g.Persona, g.ServerKey, g.ToolName, g.DataClasses, g.CallsPerMinute, true, b.ExpiresAt, CapabilityRules.Label(g.Kind)))))
            .ToList();
        grants = ApplyNonProductionRule(agent.ExternalKey, environment, grants, floors);
        var servers = grants.Count == 0
            ? []
            : (await catalog.ByKeysAsync(grants.Select(g => g.ServerKey), cancellationToken)).Values
                .Where(s => s.Status == ServerStatus.Active && s.EvaluateForwarding(compliance, now).Count == 0 && stack.Violations(s, now).Count == 0)
                .ToList();
        var routable = servers.Select(s => s.Key).ToHashSet();
        grants = WithToolDefaultRates(grants, servers).Where(g => routable.Contains(g.ServerKey)).ToList();
        var personas = await PersonaRequirementsAsync(grants, cancellationToken);

        return new EffectivePolicyDto(
            agent.Id,
            agent.ExternalKey,
            agent.Name,
            agent.LifecycleState.ToString().ToLowerInvariant(),
            environment.ToString().ToLowerInvariant(),
            principalId,
            agent.SponsorId,
            contract?.Id,
            contract?.Version,
            contract?.AgentCallsPerMinute,
            grants,
            servers.OrderBy(s => s.Key).Select(s => s.ToGatewayDto(compliance)).ToList(),
            compliance.ToGatewaySettings(),
            contract?.ShadowUntil,
            floors.Count == 0 ? null : WithFormerIds(floors),
            identity.State.ToString().ToLowerInvariant(),
            tier,
            contract is null || contract.Budgets.Count == 0 ? null : contract.Budgets.Select(b => new PolicyBudgetDto(b.Persona, b.TokensPerDay, b.SpendPerMonth, b.Currency)).ToList(),
            agent.Escalation.Count == 0 ? null : agent.Escalation.Select(r => new PolicyEscalationRouteDto(r.Severity, r.Role, r.Channel, r.AckSlaMinutes)).ToList(),
            personas,
            compliance.RequirementsForTier(tier) is { } required && required != TierRequirements.None
                ? new PolicyTierRequirementsDto(required.RequireHumanApprovalForWrites, required.MaxSessionMinutes)
                : null,
            contract is null || contract.HandoffRoutes.Count == 0
                ? null
                : contract.HandoffRoutes.Select(r => new PolicyHandoffRouteDto(r.Persona, r.Role, r.Channel, r.AckMinutes, r.Fallback, r.TranscriptAllowed, r.RealTime)).ToList(),
            identity.IdentityProvider);

    }

    /// <summary>
    /// Returns what each granted persona requires of the subject token (persona-assurance). A grant whose persona has no record
    /// (validation refuses those, so only legacy data) gets the strictest AAL, so it cannot be used below it.
    /// </summary>
    private async Task<List<PolicyPersonaDto>> PersonaRequirementsAsync(List<PolicyGrantDto> grants, CancellationToken cancellationToken)
    {
        var ids = grants.Select(g => g.Persona).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return [];

        var records = await db.Personas.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, StringComparer.Ordinal, cancellationToken);
        return ids.Order(StringComparer.Ordinal).Select(id =>
        {
            if (!records.TryGetValue(id, out var persona)) return new PolicyPersonaDto(id, null, 3, null, PolicyPersonaDto.External);
            var required = PersonaRequirements.For(persona, grants.Where(g => g.Persona == id).SelectMany(g => g.DataClasses), compliance);
            return new PolicyPersonaDto(id, persona.IdentityProvider, required.MinimumAal, required.MinimumIal, persona.Audience.ToString().ToLowerInvariant());
        }).ToList();
    }

    /// <summary>
    /// Returns the agent's effective risk tier (<see cref="EffectiveRiskTier"/>): an unapproved assessment never lowers it.
    /// </summary>
    private async Task<int> TierAsync(Agent agent, CancellationToken cancellationToken) =>
        EffectiveRiskTier.For(agent.RiskTier, await db.RiskAssessments.AsNoTracking().Where(r => r.AgentId == agent.Id).ToListAsync(cancellationToken), compliance);

    /// <summary>
    /// Returns the agent's break-glass grants that are active now.
    /// </summary>
    private async Task<List<BreakGlassGrant>> ActiveBreakGlassAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var candidates = await db.BreakGlassGrants.AsNoTracking()
            .Where(g => g.AgentId == agentId && g.Status == BreakGlassStatus.Active)
            .ToListAsync(cancellationToken);
        return candidates.Where(g => g.IsActiveAt(now)).ToList();
    }

    /// <summary>
    /// Returns the highest-version contract that is approved and inside its effective window.
    /// </summary>
    private async Task<AccessContract?> EnforceableContractAsync(Guid agentId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var approved = await db.AccessContracts.AsNoTracking()
            .Where(c => c.AgentId == agentId && c.Status == ContractStatus.Approved)
            .OrderByDescending(c => c.Version)
            .ToListAsync(cancellationToken);
        return approved.FirstOrDefault(c => c.IsEnforceableAt(now));
    }

    /// <summary>
    /// Gives a tool grant without its own rate the tool's default rate (ADR-0013 decision 1); without either the
    /// gateway default applies.
    /// </summary>
    private static List<PolicyGrantDto> WithToolDefaultRates(List<PolicyGrantDto> grants, IReadOnlyList<McpServer> servers)
    {
        var byKey = servers.ToDictionary(s => s.Key, StringComparer.Ordinal);
        return grants.Select(g => g.CallsPerMinute is null && g.Kind == CapabilityKinds.Tool && byKey.GetValueOrDefault(g.ServerKey)?.FindTool(g.ToolName)?.DefaultCallsPerMinute is { } rate
                ? g with { CallsPerMinute = rate }
                : g)
            .ToList();
    }

    /// <summary>
    /// Adds each floor under its control's former ids, so a gateway older than ADR-0029 still applies it.
    /// </summary>
    private static Dictionary<string, string> WithFormerIds(IReadOnlyDictionary<string, string> floors) =>
        floors.SelectMany(f => (ControlCatalog.Find(f.Key)?.FormerIds ?? []).Prepend(f.Key), (f, id) => (id, f.Value))
            .ToDictionary(p => p.id, p => p.Value, StringComparer.Ordinal);

    /// <summary>
    /// Removes grants over regulated data for a non-production identity when nonprod-data is enforced; in audit mode keeps them
    /// and logs what would have been removed.
    /// </summary>
    private List<PolicyGrantDto> ApplyNonProductionRule(string externalKey, EnvironmentType environment, List<PolicyGrantDto> grants, IReadOnlyDictionary<string, string> floors)
    {
        if (EnvironmentRules.MayHoldRegulatedData(environment)) return grants;
        var mode = controls.ModeFor(RegistryControls.NonProductionRegulatedData, ControlTarget.Agent(externalKey));
        if (floors.TryGetValue(RegistryControls.NonProductionRegulatedData, out var floorText) && ControlModes.TryParse(floorText, out var floor) && floor > mode) mode = floor;
        if (mode == ControlMode.Off) return grants;

        var allowed = grants.Where(g => !g.DataClasses.Any(compliance.IsRegulatedDataClass)).ToList();
        if (mode == ControlMode.Enforce || allowed.Count == grants.Count) return allowed;

        logger.LogWarning(
            "Audit: agent {ExternalKey} in {Environment} keeps {Count} regulated grant(s) (nonprod-data in audit mode).",
            externalKey, environment, grants.Count - allowed.Count);
        RegistryControlAudit.Record(http.HttpContext, RegistryControls.NonProductionRegulatedData, "regulated_outside_production");
        return grants;
    }
}
