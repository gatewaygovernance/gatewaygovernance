using Registry.Domain.Catalog;

namespace Registry.Domain.Contracts;

/// <summary>
/// One permission in an access contract: a persona may use a capability (call a tool, get a prompt, read a resource)
/// on a server, touching exactly the listed data classes (persona x capability x data class, RG-F02).
/// </summary>
/// <param name="Persona">Subject persona from the active profiles.</param>
/// <param name="ServerKey">MCP server catalog key.</param>
/// <param name="ToolName">Capability name on that server (tool, prompt or resource, per <paramref name="Kind"/>).</param>
/// <param name="DataClasses">Data classes acknowledged for the capability; must equal its declared classes.</param>
/// <param name="CallsPerMinute">Per-capability rate ceiling for this agent, or <c>null</c> for the gateway default.</param>
/// <param name="Kind">Capability kind; grants stored before prompts and resources existed are tools.</param>
/// <param name="CaptureContent">Whether telemetry may record this capability's arguments and results (OB-S01, ADR-0016); never over regulated data.</param>
public sealed record ContractGrant(
    string Persona, string ServerKey, string ToolName, IReadOnlyList<string> DataClasses, int? CallsPerMinute, CapabilityKind Kind = CapabilityKind.Tool, bool CaptureContent = false);

/// <summary>
/// Editable content of a contract version.
/// </summary>
/// <param name="Grants">Grants.</param>
/// <param name="EffectiveFrom">Start of the enforceable window.</param>
/// <param name="ExpiresAt">End of the enforceable window, or <c>null</c>.</param>
/// <param name="AgentCallsPerMinute">Agent-wide rate ceiling, or <c>null</c> for the gateway default.</param>
/// <param name="ShadowUntil">End of a migration shadow period, or <c>null</c> (no shadow).</param>
/// <param name="Budgets">Spend and usage ceilings (ADR-0016 decision 6).</param>
/// <param name="HandoffRoutes">Where each persona's tasks go on a handoff to a person (ADR-0021).</param>
public sealed record ContractTerms(
    IReadOnlyList<ContractGrant> Grants,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? ExpiresAt,
    int? AgentCallsPerMinute,
    DateTimeOffset? ShadowUntil = null,
    IReadOnlyList<ContractBudget>? Budgets = null,
    IReadOnlyList<ContractHandoffRoute>? HandoffRoutes = null);

/// <summary>
/// An entry in a contract's immutable approval chain.
/// </summary>
/// <param name="ActorId">Actor identity.</param>
/// <param name="Action">created, updated, submitted, reviewed, rejected, approved or revoked.</param>
/// <param name="At">Time of the action.</param>
/// <param name="Comment">Optional comment.</param>
public sealed record WorkflowStep(string ActorId, string Action, DateTimeOffset At, string? Comment);
