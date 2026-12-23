using System.Text.RegularExpressions;
using Platform.Controls.Catalog;
using Registry.Domain.Common;

namespace Registry.Domain.Controls;

/// <summary>
/// Lifecycle of a control exception.
/// </summary>
public enum ControlExceptionStatus
{
    /// <summary>Awaiting a decision.</summary>
    Requested,

    /// <summary>Approved by someone other than the requester; applies until it expires or is revoked.</summary>
    Approved,

    /// <summary>Refused.</summary>
    Rejected,

    /// <summary>Withdrawn after approval; components stop applying it on their next check.</summary>
    Revoked,
}

/// <summary>
/// An approved deviation that lets a component run a control below its default (ADR-0011 decision 6). The record
/// names exactly what it permits: one component, one control, and optionally one target. A controls file citing the
/// exception's reference is confirmed only while the record is approved, unexpired, and covers what the file claims.
/// </summary>
public sealed partial class ControlException : IAuditable
{
    private ControlException()
    {
    }

    /// <summary>Record id.</summary>
    public Guid Id { get; private set; }

    /// <summary>Reference cited in controls files (e.g. <c>EXC-2026-014</c>); unique.</summary>
    public string Reference { get; private set; } = string.Empty;

    /// <summary>Component the exception applies to (<c>mcp-gateway</c>, <c>registry</c>, ...).</summary>
    public string Component { get; private set; } = string.Empty;

    /// <summary>Control key (e.g. <c>token-claim-screening</c>).</summary>
    public string ControlId { get; private set; } = string.Empty;

    /// <summary>Target kind (<c>agents</c>, <c>servers</c>, <c>providers</c>, <c>models</c>), or <c>null</c> for the component default.</summary>
    public string? TargetKind { get; private set; }

    /// <summary>Target name, with <see cref="TargetKind"/>.</summary>
    public string? TargetName { get; private set; }

    /// <summary>Why the deviation is needed and how the risk is handled.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Last day (UTC) the exception applies.</summary>
    public DateOnly ExpiresOn { get; private set; }

    /// <summary>Who requested it.</summary>
    public string RequestedBy { get; private set; } = string.Empty;

    /// <summary>When it was requested.</summary>
    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>Current status.</summary>
    public ControlExceptionStatus Status { get; private set; }

    /// <summary>Who approved, rejected or revoked it.</summary>
    public string? DecidedBy { get; private set; }

    /// <summary>When it was last decided.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Reason given for a rejection or revocation.</summary>
    public string? DecisionReason { get; private set; }

    /// <summary>Last change.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <inheritdoc />
    public string AuditId => Id.ToString();

    /// <summary>
    /// Requests an exception.
    /// </summary>
    /// <param name="reference">Reference cited in controls files.</param>
    /// <param name="component">Component.</param>
    /// <param name="controlId">Control key, or a former id.</param>
    /// <param name="targetKind">Target kind, or <c>null</c>.</param>
    /// <param name="targetName">Target name, with a target kind.</param>
    /// <param name="reason">Justification.</param>
    /// <param name="expiresOn">Last day it applies.</param>
    /// <param name="maxDays">Longest exception allowed.</param>
    /// <param name="requestedBy">Requester.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The request.</returns>
    /// <exception cref="DomainRuleException">When a field is invalid or the expiry is outside the allowed window.</exception>
    public static ControlException Request(
        string reference, string component, string controlId, string? targetKind, string? targetName, string reason, DateOnly expiresOn, int maxDays, string requestedBy, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (expiresOn < today || expiresOn > today.AddDays(maxDays))
        {
            throw new DomainRuleException("control_exception.expiry_out_of_range", $"An exception must expire between today and {maxDays} days from now.");
        }

        if ((targetKind is null) != (targetName is null) || (targetKind is not null && !TargetKinds.Contains(targetKind)))
        {
            throw new DomainRuleException("control_exception.target_invalid", $"A target needs both a kind ({string.Join(", ", TargetKinds)}) and a name.");
        }

        return new ControlException
        {
            Id = Guid.NewGuid(),
            Reference = Matching(reference, ReferencePattern(), "reference"),
            Component = Matching(component, ComponentPattern(), "component"),
            ControlId = KnownControl(controlId),
            TargetKind = targetKind,
            TargetName = targetName is null ? null : Guard.NotBlank(targetName, "targetName"),
            Reason = Guard.NotBlank(reason, "reason"),
            ExpiresOn = expiresOn,
            RequestedBy = Guard.NotBlank(requestedBy, "requestedBy"),
            RequestedAt = now,
            Status = ControlExceptionStatus.Requested,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// Approves the request; the approver must not be the requester (SP-06 separation of duties).
    /// </summary>
    /// <param name="approverId">Approver.</param>
    /// <param name="now">Current time.</param>
    /// <exception cref="DomainRuleException">When not requested, self-approved, or already expired.</exception>
    public void Approve(string approverId, DateTimeOffset now)
    {
        RequireStatus(ControlExceptionStatus.Requested);
        var approver = Guard.NotBlank(approverId, "approverId");
        if (approver == RequestedBy) throw new DomainRuleException("sod.self_approval", "The requester cannot approve their own control exception.");
        if (ExpiresOn < DateOnly.FromDateTime(now.UtcDateTime)) throw new DomainRuleException("control_exception.expired", "The exception has already expired.");
        Decide(ControlExceptionStatus.Approved, approver, null, now);
    }

    /// <summary>
    /// Rejects the request.
    /// </summary>
    /// <param name="actorId">Decider.</param>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    public void Reject(string actorId, string reason, DateTimeOffset now)
    {
        RequireStatus(ControlExceptionStatus.Requested);
        Decide(ControlExceptionStatus.Rejected, Guard.NotBlank(actorId, "actorId"), Guard.NotBlank(reason, "reason"), now);
    }

    /// <summary>
    /// Revokes an approved exception; components stop applying it on their next check.
    /// </summary>
    /// <param name="actorId">Decider.</param>
    /// <param name="reason">Why.</param>
    /// <param name="now">Current time.</param>
    public void Revoke(string actorId, string reason, DateTimeOffset now)
    {
        RequireStatus(ControlExceptionStatus.Approved);
        Decide(ControlExceptionStatus.Revoked, Guard.NotBlank(actorId, "actorId"), Guard.NotBlank(reason, "reason"), now);
    }

    /// <summary>
    /// Returns whether the record approves what a controls file claims.
    /// </summary>
    /// <param name="component">Component.</param>
    /// <param name="controlId">Control key, or a former id.</param>
    /// <param name="targetKind">Target kind, or <c>null</c>.</param>
    /// <param name="targetName">Target name, or <c>null</c>.</param>
    /// <param name="claimedExpiry">Expiry the file gives; must not outlast the record.</param>
    /// <param name="now">Current time.</param>
    /// <returns><c>true</c> when approved, unexpired and matching.</returns>
    public bool Covers(string component, string controlId, string? targetKind, string? targetName, DateOnly claimedExpiry, DateTimeOffset now) =>
        Status == ControlExceptionStatus.Approved
        && DateOnly.FromDateTime(now.UtcDateTime) <= ExpiresOn
        && claimedExpiry <= ExpiresOn
        && Component == component
        && ControlId == ControlCatalog.Canonical(controlId)
        && TargetKind == targetKind
        && TargetName == targetName;

    /// <inheritdoc />
    public object ToAuditSnapshot() => new
    {
        Id, Reference, Component, ControlId, TargetKind, TargetName, Reason, ExpiresOn, RequestedBy, Status, DecidedBy, DecidedAt, DecisionReason,
    };

    /// <summary>Target kinds a control can be overridden for.</summary>
    private static readonly string[] TargetKinds = ["agents", "servers", "providers", "models"];

    /// <summary>
    /// Requires a status for a transition.
    /// </summary>
    private void RequireStatus(ControlExceptionStatus expected)
    {
        if (Status != expected) throw new DomainRuleException("lifecycle.invalid_transition", $"A {Status} control exception cannot be changed this way.");
    }

    /// <summary>
    /// Records a decision.
    /// </summary>
    private void Decide(ControlExceptionStatus status, string actor, string? reason, DateTimeOffset now)
    {
        Status = status;
        DecidedBy = actor;
        DecidedAt = now;
        DecisionReason = reason;
        UpdatedAt = now;
    }

    /// <summary>
    /// Returns the current key of a known control.
    /// </summary>
    private static string KnownControl(string controlId)
    {
        var id = Guard.NotBlank(controlId, "controlId");
        return ControlCatalog.IsControl(id) ? ControlCatalog.Canonical(id) : throw new DomainRuleException("validation.controlId_invalid", $"'{id}' is not a known control.");
    }

    /// <summary>
    /// Returns a trimmed value that matches a pattern.
    /// </summary>
    private static string Matching(string value, Regex pattern, string field)
    {
        var trimmed = Guard.NotBlank(value, field);
        return pattern.IsMatch(trimmed) ? trimmed : throw new DomainRuleException($"validation.{field}_invalid", $"'{field}' is not valid.");
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9-]{2,63}$")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,63}$")]
    private static partial Regex ComponentPattern();
}
