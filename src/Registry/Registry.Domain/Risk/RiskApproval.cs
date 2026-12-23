namespace Registry.Domain.Risk;

/// <summary>
/// One approver's sign-off on a risk assessment.
/// </summary>
/// <param name="ApproverId">Stable identity of the approver (token subject / object id).</param>
/// <param name="Role">Role the approver signed in, e.g. <c>PrivacyOfficer</c>.</param>
/// <param name="Comment">Optional comment.</param>
/// <param name="ApprovedAt">Time of approval.</param>
public sealed record RiskApproval(string ApproverId, string Role, string? Comment, DateTimeOffset ApprovedAt);
