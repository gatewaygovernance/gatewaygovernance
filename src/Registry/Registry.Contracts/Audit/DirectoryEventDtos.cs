namespace Registry.Contracts.Audit;

/// <summary>
/// Directory audit events forwarded to the registry (HI-03): any change to a workload principal, such as creation,
/// tag or credential changes. The registry only uses them to reconcile early; it reads the directory itself.
/// </summary>
/// <param name="Events">Events, 1-500.</param>
public sealed record DirectoryEventsRequest(IReadOnlyList<DirectoryEventDto> Events);

/// <summary>One directory audit event.</summary>
/// <param name="Type">Directory activity, e.g. <c>Add service principal</c>.</param>
/// <param name="PrincipalId">The principal's object id.</param>
/// <param name="OccurredAt">When it happened, if known.</param>
public sealed record DirectoryEventDto(string Type, string PrincipalId, DateTimeOffset? OccurredAt);
