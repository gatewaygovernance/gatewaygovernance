using Registry.Domain.Common;
using Registry.Domain.Compliance;

namespace Registry.Domain.Agents;

/// <summary>
/// An AI agent registered in the system of record: who sponsors it, how it is identified, what data it touches,
/// which vendors and connectors it depends on, and where it is in its lifecycle.
/// </summary>
public sealed partial class Agent : AggregateRoot, IAuditable
{
    /// <summary>Required by EF Core for materialization.</summary>
    private Agent()
    {
    }

    /// <summary>Primary key.</summary>
    public Guid Id { get; private set; }

    /// <summary>Stable external key (e.g. repository slug); natural key for bulk import. Immutable.</summary>
    public string ExternalKey { get; private set; } = string.Empty;

    /// <summary>Display name.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>Accountable sponsor.</summary>
    public Guid SponsorId { get; private set; }

    /// <summary>Day-to-day operator.</summary>
    public Guid? OperatorId { get; private set; }

    /// <summary>Periodic access reviewer.</summary>
    public Guid? ReviewerId { get; private set; }

    /// <summary>Agent classification.</summary>
    public AgentClass Class { get; private set; }

    /// <summary>Risk tier 1-4.</summary>
    public int RiskTier { get; private set; }

    /// <summary>Sensitive data category ids from the active compliance profiles, sorted and distinct.</summary>
    public List<string> SensitiveDataCategories { get; private set; } = [];

    /// <summary>Business theme for reporting roll-ups.</summary>
    public Guid BusinessThemeId { get; private set; }

    /// <summary>Creation path.</summary>
    public CreatedVia CreatedVia { get; private set; }

    /// <summary>Git commit that registered or last changed the agent.</summary>
    public string? RegistrationCommit { get; private set; }

    /// <summary>Current lifecycle state.</summary>
    public LifecycleState LifecycleState { get; private set; }

    /// <summary>What the agent is for (sponsor view, recertification).</summary>
    public string? Purpose { get; private set; }

    /// <summary>Who the agent serves: <c>internal</c>, <c>partner</c> or <c>public</c>.</summary>
    public string? Audience { get; private set; }

    /// <summary>Runtime stack (AR-F01), judged by the approved-stack policy's agent SDKs.</summary>
    public Registry.Domain.Catalog.ServerStack? Runtime { get; private set; }

    /// <summary>Alert routes by severity (CP-O04); the sponsor is the fallback.</summary>
    public List<EscalationRoute> Escalation { get; private set; } = [];

    /// <summary>Principal that registered the agent; it may not approve or activate it (SP-06). <c>null</c> for agents registered before ADR-0012.</summary>
    public string? CreatedBy { get; private set; }

    /// <summary>Identities, each with its own state (ADR-0012): at most one not disabled per environment; disabled ones are kept for the record.</summary>
    public List<AgentIdentity> Environments { get; private set; } = [];

    /// <summary>Models used.</summary>
    public List<ModelUsed> ModelsUsed { get; private set; } = [];

    /// <summary>MCP connectors used.</summary>
    public List<Connector> Connectors { get; private set; } = [];

    /// <summary>Registration time.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Last change time; touched by every mutation so the aggregate is always audited as a whole.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Every vendor referenced by the agent's models and connectors.</summary>
    public IReadOnlySet<Guid> VendorIds => ToDefinition().VendorIds;

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Registers a new agent in the Draft state.
    /// </summary>
    /// <param name="externalKey">Stable external key.</param>
    /// <param name="definition">Agent details.</param>
    /// <param name="compliance">Active compliance rules used to validate categories.</param>
    /// <param name="now">Current time.</param>
    /// <param name="enforceClassRule">Whether a declared class contradicting the creation path is refused (agent-class).</param>
    /// <param name="createdBy">Registering principal, kept for separation of duties.</param>
    /// <returns>The new agent.</returns>
    public static Agent Register(string externalKey, AgentDefinition definition, ComplianceContext compliance, DateTimeOffset now, bool enforceClassRule = true, string? createdBy = null)
    {
        var agent = new Agent
        {
            Id = Guid.NewGuid(),
            ExternalKey = Guard.NotBlank(externalKey, "externalKey"),
            LifecycleState = LifecycleState.Draft,
            CreatedAt = now,
            CreatedBy = Guard.Optional(createdBy),
        };
        agent.Apply(definition, compliance, now, enforceClassRule);
        return agent;
    }

    /// <summary>
    /// Returns whether the agent touches any category that is regulated under the active profiles.
    /// </summary>
    /// <param name="compliance">Active compliance rules.</param>
    /// <returns><c>true</c> when at least one category is regulated.</returns>
    public bool HandlesRegulatedData(ComplianceContext compliance) => SensitiveDataCategories.Any(compliance.IsRegulated);

    /// <summary>
    /// Updates the agent. Material changes (risk tier, data categories, models, connectors) and identity changes are
    /// only allowed in Draft, because they invalidate the approval; outside Draft identities change through
    /// <see cref="ReplaceIdentities"/>. The sponsor and the creation path (and so the class) never change here: a
    /// sponsor assigner reassigns the sponsor, and a class change is a promotion (agent-class, class-limits).
    /// </summary>
    /// <param name="definition">New agent details.</param>
    /// <param name="compliance">Active compliance rules.</param>
    /// <param name="now">Current time.</param>
    /// <param name="enforceClassRule">Whether a declared class contradicting the creation path is refused (agent-class).</param>
    /// <returns><c>true</c> when anything changed.</returns>
    /// <exception cref="DomainRuleException">When the agent is retired or retiring, a field fixed at registration changes, or a material or identity change is attempted outside Draft.</exception>
    public bool Update(AgentDefinition definition, ComplianceContext compliance, DateTimeOffset now, bool enforceClassRule = true)
    {
        ThrowIfRetiredOrRetiring();
        var normalized = Normalize(definition, compliance, enforceClassRule);
        DomainRuleException.ThrowIfAny(RegistrationFieldChanges(normalized));

        if (LifecycleState != LifecycleState.Draft && IsMaterialChange(normalized))
        {
            throw new DomainRuleException(
                "lifecycle.requires_draft",
                "Risk tier, data categories, models and connectors can only change while the agent is in Draft.");
        }

        if (LifecycleState != LifecycleState.Draft && !SameIdentities(normalized.Environments, CurrentEnvironments()))
        {
            throw new DomainRuleException(
                "agent.identity_change_requires_identity_admin",
                "Outside Draft, an identity administrator adds, changes or removes identities with PUT /v1/agents/{id}/identities.");
        }

        return Assign(normalized, now);
    }

    /// <summary>
    /// Moves the agent to a new lifecycle state after the relevant guards pass, and raises <see cref="AgentStateChanged"/>.
    /// </summary>
    /// <param name="target">Requested state.</param>
    /// <param name="context">Loaded guard inputs.</param>
    /// <param name="reason">Optional reason recorded on the event.</param>
    /// <exception cref="DomainRuleException">When the transition is not allowed or a guard fails.</exception>
    public void TransitionTo(LifecycleState target, GuardContext context, string? reason)
    {
        DomainRuleException.ThrowIfAny(EvaluateTransition(target, context));
        if (target == LifecycleState.Active && RecertificationDueAt is null) Schedule(context.Compliance.Lifecycle, context.Now);
        ChangeState(target, Guard.Optional(reason), context.Now);
    }

    /// <summary>
    /// Changes one environment's identity state (ADR-0012 decision 2). Raises <see cref="AgentStateChanged"/> so
    /// gateways drop the cached policy and the change takes effect on the next call.
    /// </summary>
    /// <param name="environment">Environment.</param>
    /// <param name="state">New state.</param>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When the agent has no identity there, the agent is retired, or a disabled identity would be re-enabled.</exception>
    public void SetIdentityState(EnvironmentType environment, IdentityState state, string reason, DateTimeOffset now) =>
        ChangeIdentityState(
            IdentityIn(environment) ?? throw new DomainRuleException("agent.identity_not_found", $"The agent has no {environment} identity."),
            state,
            reason,
            now);

    /// <summary>
    /// Returns the agent's current details as a definition, e.g. to compare against an import.
    /// </summary>
    /// <returns>The current definition.</returns>
    public AgentDefinition ToDefinition() => new(
        Name, SponsorId, OperatorId, ReviewerId, Class, RiskTier, SensitiveDataCategories, BusinessThemeId,
        CreatedVia, RegistrationCommit, [.. Environments.Select(e => e.ToEnvironment())], ModelsUsed, Connectors, Purpose, Audience, Escalation, Runtime);

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, ExternalKey, Name, SponsorId, OperatorId, ReviewerId, Class, RiskTier, SensitiveDataCategories,
        BusinessThemeId, CreatedVia, RegistrationCommit, LifecycleState, Environments, ModelsUsed, Connectors,
        Purpose, Audience, Escalation, Runtime, CreatedBy, ExpiresAt, RecertificationDueAt, LastRecertifiedAt, SponsorVacantSince, SponsorReassignmentDueAt, RetiringSince, RetirementReason,
    };

    /// <summary>
    /// Returns the guard violations for a requested transition, including invalid-transition errors.
    /// </summary>
    private IReadOnlyList<GuardViolation> EvaluateTransition(LifecycleState target, GuardContext context) =>
        (LifecycleState, target) switch
        {
            (LifecycleState.Draft, LifecycleState.Approved) => [.. AgentGuards.ForApproval(this, context), .. AgentGuards.ForSeparationOfDuties(this, context)],
            (LifecycleState.Approved or LifecycleState.Suspended, LifecycleState.Active) =>
                [.. AgentGuards.ForActivation(this, context), .. AgentGuards.ForLifecycle(this, context), .. AgentGuards.ForSeparationOfDuties(this, context)],
            (LifecycleState.Active, LifecycleState.Suspended) => [],
            (not (LifecycleState.Retired or LifecycleState.Retiring), LifecycleState.Retired or LifecycleState.Retiring) =>
                [new GuardViolation("lifecycle.use_retirement", "Retire an agent with POST /v1/agents/{id}/retirement, which denies, revokes and disables in order.")],
            _ => [new GuardViolation("lifecycle.invalid_transition", $"Cannot transition from {LifecycleState} to {target}.")],
        };

    /// <summary>
    /// Returns whether the normalized definition changes a field that invalidates the agent's approval.
    /// </summary>
    private bool IsMaterialChange(AgentDefinition definition) =>
        definition.RiskTier != RiskTier
        || !TextSets.SameSequence(definition.SensitiveDataCategories, SensitiveDataCategories)
        || !TextSets.SameSequence(definition.ModelsUsed, ModelsUsed)
        || !TextSets.SameSequence(definition.Connectors, Connectors);

    /// <summary>
    /// Returns the violations of a normalized definition that changes a field fixed at registration: the sponsor, the
    /// creation path or the class.
    /// </summary>
    private List<GuardViolation> RegistrationFieldChanges(AgentDefinition definition)
    {
        var violations = new List<GuardViolation>();
        if (definition.SponsorId != SponsorId)
        {
            violations.Add(new GuardViolation("agent.sponsor_immutable", "A sponsor assigner reassigns the sponsor with PUT /v1/agents/{id}/sponsor."));
        }

        if (definition.CreatedVia != CreatedVia || definition.Class != Class)
        {
            violations.Add(new GuardViolation("agent.class_immutable", "The creation path and class are fixed at registration; a class change is a promotion (class-limits)."));
        }

        return violations;
    }

    /// <summary>
    /// Validates and assigns every field of the definition, touching <see cref="UpdatedAt"/> when anything changed.
    /// </summary>
    private bool Apply(AgentDefinition definition, ComplianceContext compliance, DateTimeOffset now, bool enforceClassRule) =>
        Assign(Normalize(definition, compliance, enforceClassRule), now);

    /// <summary>
    /// Assigns every field of a normalized definition, touching <see cref="UpdatedAt"/> when anything changed.
    /// </summary>
    private bool Assign(AgentDefinition normalized, DateTimeOffset now)
    {
        if (Equivalent(ToDefinition(), normalized)) return false;

        var previousSponsor = SponsorId;
        var newIdentities = normalized.Environments.Where(e => !Environments.Any(i => i.Is(e))).ToList();
        var identities = BuildIdentities(normalized.Environments, IdentityState.Active);
        Name = normalized.Name;
        SponsorId = normalized.SponsorId;
        Purpose = normalized.Purpose;
        Audience = normalized.Audience;
        Escalation = [.. normalized.Escalation ?? []];
        Runtime = normalized.Runtime;
        OperatorId = normalized.OperatorId;
        ReviewerId = normalized.ReviewerId;
        Class = normalized.Class ?? AgentClassRules.For(normalized.CreatedVia);
        RiskTier = normalized.RiskTier;
        SensitiveDataCategories = [.. normalized.SensitiveDataCategories];
        BusinessThemeId = normalized.BusinessThemeId;
        CreatedVia = normalized.CreatedVia;
        RegistrationCommit = normalized.RegistrationCommit;
        Environments = identities;
        ModelsUsed = [.. normalized.ModelsUsed];
        Connectors = [.. normalized.Connectors];
        UpdatedAt = now;
        foreach (var identity in newIdentities) Record(AgentLifecycleKinds.IdentityCreated, $"{identity.EnvironmentType} identity {identity.IdentityPrincipalId}", now);
        if (previousSponsor != Guid.Empty && previousSponsor != SponsorId) Record(AgentLifecycleKinds.SponsorChanged, $"Sponsor {previousSponsor} replaced by {SponsorId}.", now);
        return true;
    }

    /// <summary>
    /// Validates the definition and returns it with trimmed text, normalized category sets and the disabled identities
    /// it omits, which are kept for the record.
    /// </summary>
    private AgentDefinition Normalize(AgentDefinition definition, ComplianceContext compliance, bool enforceClassRule)
    {
        var categories = TextSets.Normalize(definition.SensitiveDataCategories);
        var unknown = categories.Where(c => !compliance.IsKnownCategory(c)).ToList();
        if (unknown.Count > 0)
        {
            throw new DomainRuleException(
                "compliance.unknown_category",
                $"Unknown sensitive data categories: {string.Join(", ", unknown)}.");
        }

        return definition with
        {
            Name = Guard.NotBlank(definition.Name, "name"),
            SponsorId = Guard.NotEmpty(definition.SponsorId, "sponsorId"),
            BusinessThemeId = Guard.NotEmpty(definition.BusinessThemeId, "businessThemeId"),
            Class = AgentClassRules.Resolve(definition.Class, definition.CreatedVia, enforceClassRule),
            RiskTier = Guard.InRange(definition.RiskTier, 1, 4, "riskTier"),
            SensitiveDataCategories = categories,
            RegistrationCommit = Guard.Optional(definition.RegistrationCommit),
            Purpose = Guard.Optional(definition.Purpose),
            Audience = AudienceOf(definition.Audience),
            Escalation = EscalationRoute.Normalize(definition.Escalation),
            Runtime = definition.Runtime is { } r ? new Registry.Domain.Catalog.ServerStack(Guard.Optional(r.SdkName), Guard.Optional(r.SdkVersion), Guard.Optional(r.ScaffoldVersion), Guard.Optional(r.ProtocolVersion)) : null,
            Environments = NormalizeEnvironments(definition.Environments),
            ModelsUsed = definition.ModelsUsed
                .Select(m => m with { VendorId = Guard.NotEmpty(m.VendorId, "vendorId"), ModelId = Guard.NotBlank(m.ModelId, "modelId") })
                .ToList(),
            Connectors = definition.Connectors
                .Select(c => c with { McpServerKey = Guard.NotBlank(c.McpServerKey, "mcpServerKey") })
                .ToList(),
        };
    }

    /// <summary>
    /// Compares two definitions field by field, including list contents.
    /// </summary>
    private static bool Equivalent(AgentDefinition left, AgentDefinition right) =>
        left.Name == right.Name
        && left.SponsorId == right.SponsorId
        && left.OperatorId == right.OperatorId
        && left.ReviewerId == right.ReviewerId
        && left.Class == right.Class
        && left.RiskTier == right.RiskTier
        && left.BusinessThemeId == right.BusinessThemeId
        && left.CreatedVia == right.CreatedVia
        && left.RegistrationCommit == right.RegistrationCommit
        && left.Purpose == right.Purpose
        && left.Audience == right.Audience
        && TextSets.SameSequence(left.Escalation ?? [], right.Escalation ?? [])
        && left.Runtime == right.Runtime
        && TextSets.SameSequence(left.SensitiveDataCategories, right.SensitiveDataCategories)
        && SameIdentities(left.Environments, right.Environments)
        && TextSets.SameSequence(left.ModelsUsed, right.ModelsUsed)
        && TextSets.SameSequence(left.Connectors, right.Connectors);
}
