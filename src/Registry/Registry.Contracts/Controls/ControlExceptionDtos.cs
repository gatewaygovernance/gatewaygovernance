namespace Registry.Contracts.Controls;

/// <summary>
/// Request for a control exception (ADR-0011 decision 6).
/// </summary>
/// <param name="Reference">Reference the controls file will cite (e.g. <c>EXC-2026-014</c>).</param>
/// <param name="Component">Component (<c>mcp-gateway</c>, <c>registry</c>, ...).</param>
/// <param name="ControlId">Control id.</param>
/// <param name="TargetKind">Target kind, or <c>null</c> for the component default.</param>
/// <param name="TargetName">Target name, with a target kind.</param>
/// <param name="Reason">Justification and compensating measures.</param>
/// <param name="ExpiresOn">Last day it applies.</param>
public sealed record ControlExceptionRequest(
    string Reference, string Component, string ControlId, string? TargetKind, string? TargetName, string Reason, DateOnly ExpiresOn);

/// <summary>
/// A control exception.
/// </summary>
/// <param name="Id">Record id.</param>
/// <param name="Reference">Reference.</param>
/// <param name="Component">Component.</param>
/// <param name="ControlId">Control id.</param>
/// <param name="TargetKind">Target kind.</param>
/// <param name="TargetName">Target name.</param>
/// <param name="Reason">Justification.</param>
/// <param name="ExpiresOn">Last day it applies.</param>
/// <param name="Status">Requested, Approved, Rejected or Revoked.</param>
/// <param name="RequestedBy">Requester.</param>
/// <param name="RequestedAt">Request time.</param>
/// <param name="DecidedBy">Who decided last.</param>
/// <param name="DecidedAt">When.</param>
/// <param name="DecisionReason">Rejection or revocation reason.</param>
public sealed record ControlExceptionResponse(
    Guid Id,
    string Reference,
    string Component,
    string ControlId,
    string? TargetKind,
    string? TargetName,
    string Reason,
    DateOnly ExpiresOn,
    string Status,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionReason);

/// <summary>
/// A rejection or revocation.
/// </summary>
/// <param name="Reason">Why.</param>
public sealed record ControlExceptionDecision(string Reason);
